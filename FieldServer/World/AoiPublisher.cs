using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// AOI 패킷을 받아 세션 큐에 넣어 주는 쪽. Field 로직 스레드(FieldRuntime)가 구현한다.
///
/// 반드시 제네릭이어야 한다. MemoryPack은 컴파일 시점의 타입 <typeparamref name="T"/>로 직렬화하므로,
/// 여기를 <c>PacketBase</c>로 받으면 파생 타입의 필드가 통째로 빠진 6바이트짜리 껍데기가 나간다.
/// 클라이언트는 그것을 조용히 "빈 EntityEnter"로 읽는다 — 오류 하나 없이 화면만 비는 종류의 버그다.
/// </summary>
public interface IAoiPacketSink
{
    /// <summary>큐에 실었으면 true. 버렸으면(큐 가득·프레임 초과) false — 그러면 발행자가 "보냈다"는 기억을 되돌려 다음 주기에 다시 보낸다.</summary>
    bool QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) where T : PacketBase;
}

/// <summary>
/// 한 세션이 이번 주기에 받아야 할 Enter·Delta·Leave를 만든다.
///
/// 흐름은 <c>mmorpg-server-architecture-book.html#ch10</c>의 AOI 설계 그대로다.
///   1. 공간 격자로 현재 가시 집합을 구한다.
///   2. 세션이 이미 알고 있는 집합과 비교해 Leave → Enter → Delta 순으로 만든다.
///   3. 보낸 값을 세션의 기억에 새로 적어 다음 주기의 비교 기준으로 삼는다.
///
/// 순서가 Leave → Enter → Delta인 이유: Leave와 Enter는 클라이언트의 가시 집합 자체를 바꾸고,
/// Delta는 그 집합 안의 값만 고친다. 먼저 집합을 맞춰 두어야 Delta가 없는 엔티티를 가리키지 않는다.
///
/// 그릇(<see cref="PlayerEnterData"/> 등)은 주기마다 새로 만들지 않고 여기서 재사용한다.
/// 32명이면 주기마다 1,000개가 넘는 객체가 생기던 자리다.
///
/// Field 로직 스레드에서만 호출한다.
/// </summary>
public sealed class AoiPublisher(FieldWorld world, FieldOptions options)
{
    // 한 패킷에 담는 최대 개수. 최악의 항목 크기를 곱해도 프레임 상한(8,192B) 안에 들어가게 잡았다.
    // 예전 코드는 7,000바이트를 넘으면 예외를 던져 그 맵의 링크 전체를 끊었다 — 접속자가 늘수록
    // 반드시 터지는 구조였다. 지금은 넘칠 일 자체가 없도록 나눠 보낸다.
    private const int MaxPlayerEntersPerPacket = 20;
    private const int MaxNpcEntersPerPacket = 100;
    private const int MaxPlayerDeltasPerPacket = 40;
    private const int MaxNpcDeltasPerPacket = 150;
    private const int MaxLeavesPerPacket = 300;

    private readonly FieldWorld _world = world;
    private readonly FieldOptions _options = options;

    private readonly HashSet<long> _visiblePlayers = [];
    private readonly HashSet<long> _visibleNpcs = [];
    private readonly List<(float Rank, long CharacterId)> _ranked = [];
    private readonly List<long> _leftPlayers = [];
    private readonly List<long> _leftNpcs = [];
    private readonly List<PlayerEnterData> _playerEnters = [];
    private readonly List<NpcEnterData> _npcEnters = [];
    private readonly List<PlayerDeltaData> _playerDeltas = [];
    private readonly List<NpcDeltaData> _npcDeltas = [];
    private readonly Pool<PlayerEnterData> _playerEnterPool = new();
    private readonly Pool<NpcEnterData> _npcEnterPool = new();
    private readonly Pool<PlayerDeltaData> _playerDeltaPool = new();
    private readonly Pool<NpcDeltaData> _npcDeltaPool = new();

    /// <summary>이번 주기에 이 세션이 알아야 할 것을 만들어 <paramref name="sink"/>에 넘긴다.</summary>
    public void Publish(PlayerState viewer, long cycle, long tick, long timestamp, IAoiPacketSink sink)
    {
        var vision = viewer.Vision;
        _world.CollectVisible(viewer, _options.AoiRadius, _visiblePlayers, _visibleNpcs);
        if (_options.MaxVisiblePlayers > 0 && _visiblePlayers.Count > _options.MaxVisiblePlayers + 1) KeepNearestPlayers(viewer);

        _playerEnterPool.Reset();
        _npcEnterPool.Reset();
        _playerDeltaPool.Reset();
        _npcDeltaPool.Reset();
        _leftPlayers.Clear();
        _leftNpcs.Clear();
        _playerEnters.Clear();
        _npcEnters.Clear();
        _playerDeltas.Clear();
        _npcDeltas.Clear();

        // 1) 사라진 것 — 알고 있었는데 이제 안 보이는 엔티티.
        foreach (var (characterId, _) in vision.Players)
            if (!_visiblePlayers.Contains(characterId)) _leftPlayers.Add(characterId);
        foreach (var (npcId, _) in vision.Npcs)
            if (!_visibleNpcs.Contains(npcId)) _leftNpcs.Add(npcId);
        foreach (var characterId in _leftPlayers) vision.Players.Remove(characterId);
        foreach (var npcId in _leftNpcs) vision.Npcs.Remove(npcId);

        // 2) 새로 보이는 것과 3) 바뀐 것.
        foreach (var characterId in _visiblePlayers)
        {
            if (!_world.TryGetByCharacter(characterId, out var target)) continue;
            var x = WorldCoordinate.Encode(target.X);
            var y = WorldCoordinate.Encode(target.Y);

            if (!vision.Players.TryGetValue(characterId, out var seen))
            {
                var enter = _playerEnterPool.Take();
                target.FillEnter(enter, timestamp);
                _playerEnters.Add(enter);
                vision.Players[characterId] = new SessionVision.Seen(x, y, target.Facing, target.SnapshotVersion, cycle);
                continue;
            }

            var stateChanged = seen.StateVersion != target.SnapshotVersion;
            var moved = seen.X != x || seen.Y != y || seen.Facing != target.Facing;
            if (!stateChanged && !moved) continue;
            // 멀리 있는 엔티티는 주기를 늘려 보낸다. 상태가 바뀐 것은 거리와 상관없이 바로 보낸다.
            if (!stateChanged && IsFar(viewer, target.X, target.Y) && cycle - seen.SentCycle < _options.FarUpdateIntervalCycles) continue;

            var delta = _playerDeltaPool.Take();
            target.FillDelta(delta, stateChanged, timestamp);
            _playerDeltas.Add(delta);
            vision.Players[characterId] = new SessionVision.Seen(x, y, target.Facing, target.SnapshotVersion, cycle);
        }

        foreach (var npcId in _visibleNpcs)
        {
            if (!_world.TryGetNpc(npcId, out var npc)) continue;
            var x = WorldCoordinate.Encode(npc.X);
            var y = WorldCoordinate.Encode(npc.Y);

            if (!vision.Npcs.TryGetValue(npcId, out var seen))
            {
                var enter = _npcEnterPool.Take();
                npc.FillEnter(enter);
                _npcEnters.Add(enter);
                vision.Npcs[npcId] = new SessionVision.Seen(x, y, npc.Facing, npc.SnapshotVersion, cycle);
                continue;
            }

            var stateChanged = seen.StateVersion != npc.SnapshotVersion;
            var moved = seen.X != x || seen.Y != y || seen.Facing != npc.Facing;
            if (!stateChanged && !moved) continue;
            if (!stateChanged && IsFar(viewer, npc.X, npc.Y) && cycle - seen.SentCycle < _options.FarUpdateIntervalCycles) continue;

            var delta = _npcDeltaPool.Take();
            npc.FillDelta(delta, stateChanged);
            _npcDeltas.Add(delta);
            vision.Npcs[npcId] = new SessionVision.Seen(x, y, npc.Facing, npc.SnapshotVersion, cycle);
        }

        // 기억은 위에서 이미 "보냈다"로 고쳤다. 패킷이 큐에 못 실렸다면 그 기억을 되돌려야 다음 주기가 다시 보낸다.
        // 되돌리지 않으면 서버는 보냈다고 믿어 Enter를 다시 보내지 않고, 클라이언트는 영영 그 엔티티를 못 본다.
        if (!EmitLeaves(viewer, tick, sink))
        {
            // 사라졌다는 기억을 도로 남겨 두면 다음 주기가 다시 "알고 있는데 안 보인다"로 보고 Leave를 보낸다.
            foreach (var characterId in _leftPlayers) vision.Players[characterId] = default;
            foreach (var npcId in _leftNpcs) vision.Npcs[npcId] = default;
        }
        if (!EmitEnters(viewer, tick, sink))
        {
            // 기억을 지우면 다음 주기가 새로 보이는 것으로 보고 Enter를 다시 보낸다. 클라이언트는 Enter를 덮어쓰므로 중복돼도 안전하다.
            foreach (var enter in _playerEnters) vision.Players.Remove(enter.CharacterId);
            foreach (var enter in _npcEnters) vision.Npcs.Remove(enter.NpcId);
        }
        if (!EmitDeltas(viewer, tick, sink))
        {
            // 델타를 잃었다면 값이 어긋난 엔티티를 통째로 다시 Enter 하는 것이 가장 단순한 재동기화다.
            foreach (var delta in _playerDeltas) vision.Players.Remove(delta.CharacterId);
            foreach (var delta in _npcDeltas) vision.Npcs.Remove(delta.NpcId);
        }
    }

    /// <summary>
    /// 가까운 <see cref="FieldOptions.MaxVisiblePlayers"/>명(과 자기 자신)만 남긴다.
    /// 이미 보고 있는 캐릭터는 거리를 20% 짧게 쳐 준다. 경계에 선 두 사람이 주기마다 Leave·Enter를 번갈아 받는 떨림을 막는다.
    /// </summary>
    private void KeepNearestPlayers(PlayerState viewer)
    {
        _ranked.Clear();
        foreach (var characterId in _visiblePlayers)
        {
            if (!_world.TryGetByCharacter(characterId, out var target)) continue;
            var dx = target.X - viewer.X;
            var dy = target.Y - viewer.Y;
            var rank = dx * dx + dy * dy;
            if (viewer.Vision.Players.ContainsKey(characterId)) rank *= 0.64f;
            _ranked.Add((characterId == viewer.Admission.CharacterId ? -1f : rank, characterId));
        }
        _ranked.Sort((left, right) => left.Rank.CompareTo(right.Rank));
        _visiblePlayers.Clear();
        for (var i = 0; i < _ranked.Count && i <= _options.MaxVisiblePlayers; i++) _visiblePlayers.Add(_ranked[i].CharacterId);
    }

    private bool IsFar(PlayerState viewer, float x, float y)
    {
        var dx = x - viewer.X;
        var dy = y - viewer.Y;
        return dx * dx + dy * dy > _options.NearRadius * _options.NearRadius;
    }

    private bool EmitLeaves(PlayerState viewer, long tick, IAoiPacketSink sink)
    {
        var index = 0;
        var npcIndex = 0;
        var queued = true;
        while (index < _leftPlayers.Count || npcIndex < _leftNpcs.Count)
        {
            var players = Slice(_leftPlayers, ref index, MaxLeavesPerPacket);
            var npcs = Slice(_leftNpcs, ref npcIndex, MaxLeavesPerPacket);
            queued &= sink.QueueAoiPacket(viewer, new EntityLeave
            {
                MapId = viewer.MapId,
                RouteEpoch = viewer.RouteEpoch,
                ServerTick = tick,
                Players = players,
                Npcs = npcs,
            }, PacketId.EntityLeave);
        }
        return queued;
    }

    private bool EmitEnters(PlayerState viewer, long tick, IAoiPacketSink sink)
    {
        var index = 0;
        var npcIndex = 0;
        var queued = true;
        while (index < _playerEnters.Count || npcIndex < _npcEnters.Count)
        {
            var players = Slice(_playerEnters, ref index, MaxPlayerEntersPerPacket);
            var npcs = Slice(_npcEnters, ref npcIndex, MaxNpcEntersPerPacket);
            queued &= sink.QueueAoiPacket(viewer, new EntityEnter
            {
                MapId = viewer.MapId,
                MapDataVersion = SharedWorld.MapCatalog.MapDataVersion,
                RouteEpoch = viewer.RouteEpoch,
                ServerTick = tick,
                Players = players,
                Npcs = npcs,
            }, PacketId.EntityEnter);
        }
        return queued;
    }

    // 바뀐 것이 없어도 한 통은 반드시 보낸다. 클라이언트 예측 보정이 이 패킷의 입력 번호를 기준으로 삼는다.
    private bool EmitDeltas(PlayerState viewer, long tick, IAoiPacketSink sink)
    {
        var index = 0;
        var npcIndex = 0;
        var queued = true;
        do
        {
            var players = Slice(_playerDeltas, ref index, MaxPlayerDeltasPerPacket);
            var npcs = Slice(_npcDeltas, ref npcIndex, MaxNpcDeltasPerPacket);
            queued &= sink.QueueAoiPacket(viewer, new EntityDelta
            {
                MapId = viewer.MapId,
                RouteEpoch = viewer.RouteEpoch,
                ServerTick = tick,
                LastProcessedInputSequence = viewer.LastInputSequence,
                SelfX = viewer.X,
                SelfY = viewer.Y,
                SelfMoveSpeed = viewer.EffectiveMoveSpeed,
                Players = players,
                Npcs = npcs,
            }, PacketId.EntityDelta);
        }
        while (index < _playerDeltas.Count || npcIndex < _npcDeltas.Count);
        return queued;
    }

    private static T[] Slice<T>(List<T> source, ref int index, int max)
    {
        var count = Math.Min(max, source.Count - index);
        if (count <= 0) return [];
        var slice = new T[count];
        source.CopyTo(index, slice, 0, count);
        index += count;
        return slice;
    }

    /// <summary>주기마다 앞에서부터 다시 쓰는 그릇 묶음. 세션 수가 늘어도 객체 수는 최대 동시 사용량에서 멈춘다.</summary>
    private sealed class Pool<T> where T : new()
    {
        private readonly List<T> _items = [];
        private int _used;

        public void Reset() => _used = 0;

        public T Take()
        {
            if (_used == _items.Count) _items.Add(new T());
            return _items[_used++];
        }
    }
}
