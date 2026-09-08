using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

public sealed class FieldWorld
{
    private readonly Dictionary<string, PlayerState> _players = [];
    private readonly Dictionary<int, (long Epoch, long Sequence, long ReceivedAt, NpcSnapshot[] Npcs)> _npcs = [];
    public bool TryAdd(FieldJoinRequest request, RuntimeData runtime) => _players.TryAdd(request.AdmissionId, new PlayerState(request, runtime));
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
            if (timestamp - player.LastInputTimestamp > 250 || (player.DirectionX == 0 && player.DirectionY == 0)) continue;
            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 이동 속도 버프는 한 tick에 나아가는 거리를 늘린다.
            var distance = TickMoveDistance * (1f + player.BuffValue(SkillBuffKind.MoveSpeed) / 100f) * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
        }
    }
    public WorldSnapshot Snapshot(long tick) => new() { MapDataVersion = MapCatalog.MapDataVersion, ServerTick = tick,
        Players = _players.Values.Select(x => x.Snapshot(Environment.TickCount64)).ToArray(), MapId = _players.Values.FirstOrDefault()?.MapId ?? 0 };
    public bool ApplyNpcSnapshot(NpcFieldSnapshot snapshot)
    {
        if (_npcs.TryGetValue(snapshot.MapId, out var current) && (snapshot.OwnerEpoch < current.Epoch || snapshot.OwnerEpoch == current.Epoch && snapshot.Sequence <= current.Sequence)) return false;
        _npcs[snapshot.MapId] = (snapshot.OwnerEpoch, snapshot.Sequence, Environment.TickCount64, snapshot.Npcs);
        return true;
    }
    public NpcSnapshot[] NpcsFor(int mapId)
    {
        if (!_npcs.TryGetValue(mapId, out var state) || Environment.TickCount64 - state.ReceivedAt > 2000) { _npcs.Remove(mapId); return []; }
        return state.Npcs;
    }
}
