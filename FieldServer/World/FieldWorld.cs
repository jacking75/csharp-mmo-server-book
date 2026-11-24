using SharedProtocol;
using SharedWorld;
using FieldServer.Infrastructure;

namespace FieldServer.World;

public sealed class FieldWorld(StatCatalog stats, NpcTypeCatalog npcTypes, TimeProvider time, FieldOptions? options = null)
{
    /// <summary>Field 틱 주기. NPC 이동 거리 계산도 이 값을 쓴다.</summary>
    public static readonly TimeSpan TickPeriod = TimeSpan.FromMilliseconds(50);

    // 입력이 끊긴 뒤 관성으로 움직이는 시간. 경과 시간이라 단조 증가 눈금으로 잰다.
    private static readonly TimeSpan InputExpiry = TimeSpan.FromMilliseconds(250);

    private readonly StatCatalog _stats = stats;
    private readonly NpcTypeCatalog _npcTypes = npcTypes;
    private readonly TimeProvider _time = time;
    private readonly TimeSpan _saveInterval = TimeSpan.FromSeconds(options?.SaveIntervalSeconds ?? 5);
    private readonly Dictionary<string, PlayerState> _players = [];
    private readonly Dictionary<long, PlayerState> _playersByCharacter = [];
    private readonly Dictionary<long, FieldNpc> _npcs = [];

    // 플레이어와 NPC를 따로 담는다. 두 ID 공간이 겹칠 수 있어 한 격자에 섞으면 서로를 지운다.
    private readonly SpatialGrid _playerGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);
    private readonly SpatialGrid _npcGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);

    public bool TryAdd(FieldJoinRequest request, RuntimeData runtime)
    {
        if (!_players.TryAdd(request.AdmissionId, new PlayerState(request, runtime, _stats, _time)))
        {
            return false;
        }

        var player = _players[request.AdmissionId];
        player.ScheduleSave(_time.GetTimestamp(), PlayerState.SaveOffset(request.CharacterId, _saveInterval));
        _playersByCharacter[request.CharacterId] = player;
        _playerGrid.Place(request.CharacterId, player.MapId, player.X, player.Y);
        return true;
    }

    public bool TryGet(string admissionId, out PlayerState player) => _players.TryGetValue(admissionId, out player!);

    public bool TryGetByCharacter(long characterId, out PlayerState player) => _playersByCharacter.TryGetValue(characterId, out player!);

    public bool Remove(string admissionId, out PlayerState player)
    {
        if (!_players.Remove(admissionId, out player!))
        {
            return false;
        }

        _playersByCharacter.Remove(player.Admission.CharacterId);
        _playerGrid.Remove(player.Admission.CharacterId);
        return true;
    }

    public IReadOnlyCollection<PlayerState> Players => _players.Values;

    /// <summary>
    /// 이번 틱에 저장할 차례인 캐릭터를 고른다. 차례를 먼저 다음 주기로 옮겨 DB가 느려도 주기가 밀리지 않는다.
    /// </summary>
    public void CollectDueSaves(long timestamp, List<(PlayerState Player, PlayerSave Save)> due)
    {
        foreach (var player in _players.Values)
        {
            if (!player.IsSaveDue(timestamp))
            {
                continue;
            }

            player.ScheduleSave(timestamp, _saveInterval);
            if (player.TryBeginSave(out var save))
            {
                due.Add((player, save));
            }
        }
    }

    public void ApplyMove(string admissionId, MoveInput input, long timestamp)
    {
        if (TryGet(admissionId, out var player))
        {
            player.SetInput(input, timestamp);
        }
    }

    /// <summary>기본 이동 거리. 능력치 표를 읽지 못했을 때만 쓰인다(240px/s × 50ms).</summary>
    public const float TickMoveDistance = 12f;

    /// <summary>이 Field가 맡은 맵의 NPC를 배치 자료로 만든다. 시작할 때 한 번 부른다.</summary>
    public void LoadNpcs(IEnumerable<NpcSpawnData> spawns)
    {
        _npcs.Clear();
        _npcGrid.Clear();

        var walkableSpawns = spawns.Where(spawn => MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY)
            && MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY));
        foreach (var spawn in walkableSpawns)
        {
            spawn.PositionX = spawn.SpawnX;
            spawn.PositionY = spawn.SpawnY;
            var npc = new FieldNpc(spawn, _npcTypes.For(spawn.NpcTypeId), _time);
            _npcs[spawn.NpcId] = npc;
            _npcGrid.Place(npc.NpcId, npc.MapId, npc.X, npc.Y);
        }
    }

    public int NpcCount => _npcs.Count;

    public bool TryGetNpc(long npcId, out FieldNpc npc) => _npcs.TryGetValue(npcId, out npc!);

    public void Tick(long timestamp)
    {
        TickNpcs(timestamp);
        MovePlayers(timestamp);

        // 위치가 확정된 뒤에 격자를 갱신한다. 섹터를 넘지 않은 이동은 여기서 아무 일도 하지 않는다.
        foreach (var player in _players.Values)
        {
            _playerGrid.Place(player.Admission.CharacterId, player.MapId, player.X, player.Y);
        }
    }

    private void TickNpcs(long timestamp)
    {
        foreach (var npc in _npcs.Values)
        {
            npc.Tick(timestamp);

            // 죽은 NPC는 격자에서 빼 둔다. 그러면 시야 계산이 살아 있는 NPC만 후보로 본다.
            if (npc.Alive)
            {
                _npcGrid.Place(npc.NpcId, npc.MapId, npc.X, npc.Y);
            }
            else
            {
                _npcGrid.Remove(npc.NpcId);
            }
        }
    }

    private void MovePlayers(long timestamp)
    {
        foreach (var player in _players.Values)
        {
            player.ExpireBuffs(timestamp);
            if (player.Dead || _time.GetElapsedTime(player.LastInputTimestamp, timestamp) > InputExpiry
                || (player.DirectionX == 0 && player.DirectionY == 0))
            {
                continue;
            }

            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 한 tick에 나아가는 거리는 능력치 표의 초당 이동 속도에서 온다. 이동 속도 버프가 백분율로 더해진다.
            var distance = player.EffectiveMoveSpeed * (float)TickPeriod.TotalSeconds * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;

            if (MapCatalog.IsWalkable(player.MapId, x, player.Y))
            {
                player.MoveTo(x, player.Y);
            }

            if (MapCatalog.IsWalkable(player.MapId, player.X, y))
            {
                player.MoveTo(player.X, y);
            }
        }
    }

    /// <summary>
    /// 이 캐릭터에게 지금 보이는 것들을 모은다. 자기 자신도 포함된다 —
    /// 클라이언트가 남과 같은 규칙으로 자기 엔티티를 만들 수 있어야 코드가 갈리지 않는다.
    /// </summary>
    public void CollectVisible(PlayerState viewer, int radius, HashSet<long> players, HashSet<long> npcs)
    {
        players.Clear();
        npcs.Clear();
        _playerGrid.CollectNear(viewer.MapId, viewer.X, viewer.Y, radius, players);
        _npcGrid.CollectNear(viewer.MapId, viewer.X, viewer.Y, radius, npcs);
    }

    /// <summary>이 지점 둘레 <paramref name="radius"/>칸 안의 캐릭터를 모은다.</summary>
    public void CollectPlayersNear(int mapId, float x, float y, int radius, HashSet<long> into)
    {
        into.Clear();
        _playerGrid.CollectNear(mapId, x, y, radius, into);
    }

    /// <summary>전이·재접속으로 위치가 통째로 바뀐 캐릭터의 격자 등록을 즉시 맞춘다.</summary>
    public void Reposition(PlayerState player) => _playerGrid.Place(player.Admission.CharacterId, player.MapId, player.X, player.Y);

    public IEnumerable<FieldNpc> LiveNpcsOn(int mapId) => _npcs.Values.Where(npc => npc.MapId == mapId && npc.Alive);
}
