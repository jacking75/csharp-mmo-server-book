using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

public sealed class FieldWorld(StatCatalog stats, NpcTypeCatalog npcTypes, TimeProvider time)
{
    /// <summary>Field 게임 루프의 주기. NPC 이동 거리 계산도 이 값을 쓴다.</summary>
    public static readonly TimeSpan TickPeriod = TimeSpan.FromMilliseconds(50);

    // 입력이 끊긴 뒤 관성으로 움직이는 시간. 경과 시간이라 단조 증가 눈금으로 잰다.
    private static readonly TimeSpan InputExpiry = TimeSpan.FromMilliseconds(250);

    private readonly StatCatalog _stats = stats;
    private readonly NpcTypeCatalog _npcTypes = npcTypes;
    private readonly TimeProvider _time = time;
    private readonly Dictionary<string, PlayerState> _players = [];
    private readonly Dictionary<long, FieldNpc> _npcs = [];

    public bool TryAdd(FieldJoinRequest request, RuntimeData runtime) => _players.TryAdd(request.AdmissionId, new PlayerState(request, runtime, _stats, _time));
    public bool TryGet(string admissionId, out PlayerState player) => _players.TryGetValue(admissionId, out player!);
    public bool Remove(string admissionId, out PlayerState player) => _players.Remove(admissionId, out player!);
    public IReadOnlyCollection<PlayerState> Players => _players.Values;

    public void ApplyMove(string admissionId, MoveInput input, long timestamp)
    {
        if (TryGet(admissionId, out var player)) player.SetInput(input, timestamp);
    }

    /// <summary>기본 이동 거리. 능력치 표를 읽지 못했을 때만 쓰인다(240px/s × 50ms).</summary>
    public const float TickMoveDistance = 12f;

    /// <summary>이 Field가 맡은 맵의 NPC를 배치 자료로 만든다. 시작할 때 한 번 부른다(G05).</summary>
    public void LoadNpcs(IEnumerable<NpcSpawnData> spawns)
    {
        _npcs.Clear();
        foreach (var spawn in spawns.Where(spawn => MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY) && MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY)))
        {
            spawn.PositionX = spawn.SpawnX;
            spawn.PositionY = spawn.SpawnY;
            _npcs[spawn.NpcId] = new FieldNpc(spawn, _npcTypes.For(spawn.NpcTypeId), _time);
        }
    }

    public int NpcCount => _npcs.Count;
    public bool TryGetNpc(long npcId, out FieldNpc npc) => _npcs.TryGetValue(npcId, out npc!);

    public void Tick(long timestamp)
    {
        foreach (var npc in _npcs.Values) npc.Tick(timestamp);
        foreach (var player in _players.Values)
        {
            player.ExpireBuffs(timestamp);
            if (player.Dead || _time.GetElapsedTime(player.LastInputTimestamp, timestamp) > InputExpiry || (player.DirectionX == 0 && player.DirectionY == 0)) continue;
            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 한 tick에 나아가는 거리는 능력치 표의 초당 이동 속도에서 온다. 이동 속도 버프가 백분율로 더해진다.
            var distance = player.MoveSpeed * (float)TickPeriod.TotalSeconds * (1f + player.BuffValue(SkillBuffKind.MoveSpeed) / 100f) * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
        }
    }

    // 한 FieldServer가 맵을 여러 개 담을 수 있으므로 스냅샷은 요청한 맵의 플레이어만 담는다.
    public WorldSnapshot Snapshot(long tick, int mapId) => new()
    {
        MapDataVersion = MapCatalog.MapDataVersion,
        ServerTick = tick,
        Players = SnapshotPlayers(mapId),
        MapId = mapId,
    };

    private PlayerSnapshot[] SnapshotPlayers(int mapId)
    {
        var now = _time.GetTimestamp();
        return _players.Values.Where(player => player.MapId == mapId).Select(player => player.Snapshot(now)).ToArray();
    }

    /// <summary>살아 있는 NPC만 보낸다. 죽은 NPC는 리스폰까지 클라이언트 화면에서 사라진다.</summary>
    public NpcSnapshot[] NpcsFor(int mapId)
        => _npcs.Values.Where(npc => npc.MapId == mapId && npc.Alive).Select(npc => npc.Snapshot()).ToArray();

    public IEnumerable<FieldNpc> LiveNpcsOn(int mapId) => _npcs.Values.Where(npc => npc.MapId == mapId && npc.Alive);
}
