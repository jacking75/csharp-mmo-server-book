using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

public sealed class FieldWorld(TimeProvider time)
{
    // 입력이 끊긴 뒤 관성으로 움직이는 시간과 NPC 스냅샷이 상하는 시간. 둘 다 경과 시간이라 단조 증가 눈금으로 잰다.
    private static readonly TimeSpan InputExpiry = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan NpcSnapshotLifetime = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _time = time;
    private readonly Dictionary<string, PlayerState> _players = [];
    private readonly Dictionary<int, (long Epoch, long Sequence, long ReceivedAt, NpcSnapshot[] Npcs)> _npcs = [];
    public bool TryAdd(FieldJoinRequest request, RuntimeData runtime) => _players.TryAdd(request.AdmissionId, new PlayerState(request, runtime, _time));
    public bool TryGet(string admissionId, out PlayerState player) => _players.TryGetValue(admissionId, out player!);
    public bool Remove(string admissionId, out PlayerState player) => _players.Remove(admissionId, out player!);
    public IReadOnlyCollection<PlayerState> Players => _players.Values;
    public void ApplyMove(string admissionId, MoveInput input, long timestamp)
    {
        if (TryGet(admissionId, out var player)) player.SetInput(input, timestamp);
    }
    public const float TickMoveDistance = 12f;
    public void Tick(long timestamp)
    {
        foreach (var player in _players.Values)
        {
            player.ExpireBuffs(timestamp);
            if (_time.GetElapsedTime(player.LastInputTimestamp, timestamp) > InputExpiry || (player.DirectionX == 0 && player.DirectionY == 0)) continue;
            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 이동 속도 버프는 한 tick에 나아가는 거리를 늘린다.
            var distance = TickMoveDistance * (1f + player.BuffValue(SkillBuffKind.MoveSpeed) / 100f) * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
        }
    }
    // 한 FieldServer가 맵을 여러 개 담을 수 있으므로 스냅샷은 요청한 맵의 플레이어만 담는다.
    public WorldSnapshot Snapshot(long tick, int mapId) => new() { MapDataVersion = MapCatalog.MapDataVersion, ServerTick = tick,
        Players = SnapshotPlayers(mapId), MapId = mapId };
    private PlayerSnapshot[] SnapshotPlayers(int mapId)
    {
        var now = _time.GetTimestamp();
        return _players.Values.Where(x => x.MapId == mapId).Select(x => x.Snapshot(now)).ToArray();
    }
    public bool ApplyNpcSnapshot(NpcFieldSnapshot snapshot)
    {
        if (_npcs.TryGetValue(snapshot.MapId, out var current) && (snapshot.OwnerEpoch < current.Epoch || snapshot.OwnerEpoch == current.Epoch && snapshot.Sequence <= current.Sequence)) return false;
        _npcs[snapshot.MapId] = (snapshot.OwnerEpoch, snapshot.Sequence, _time.GetTimestamp(), snapshot.Npcs);
        return true;
    }
    public NpcSnapshot[] NpcsFor(int mapId)
    {
        if (!_npcs.TryGetValue(mapId, out var state) || _time.GetElapsedTime(state.ReceivedAt) > NpcSnapshotLifetime) { _npcs.Remove(mapId); return []; }
        return state.Npcs;
    }
}
