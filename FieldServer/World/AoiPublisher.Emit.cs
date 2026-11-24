using SharedProtocol;

namespace FieldServer.World;

// 모아 둔 Leave·Enter·Delta를 프레임 상한에 맞춰 나눠 보내고, 못 실린 것은 세션 기억을 되돌린다.
public sealed partial class AoiPublisher
{
    /// <summary>
    /// 기억은 앞에서 이미 "보냈다"로 고쳤다. 패킷이 큐에 못 실렸다면 그 기억을 되돌려야 다음 주기가 다시 보낸다.
    /// 되돌리지 않으면 서버는 보냈다고 믿어 Enter를 다시 보내지 않고, 클라이언트는 영영 그 엔티티를 못 본다.
    /// </summary>
    private void Emit(PlayerState viewer, long tick, IAoiPacketSink sink)
    {
        var vision = viewer.Vision;

        if (!EmitLeaves(viewer, tick, sink))
        {
            // 사라졌다는 기억을 도로 남겨 두면 다음 주기가 다시 "알고 있는데 안 보인다"로 보고 Leave를 보낸다.
            foreach (var characterId in _leftPlayers)
            {
                vision.Players[characterId] = default;
            }

            foreach (var npcId in _leftNpcs)
            {
                vision.Npcs[npcId] = default;
            }
        }

        if (!EmitEnters(viewer, tick, sink))
        {
            // 기억을 지우면 다음 주기가 새로 보이는 것으로 보고 Enter를 다시 보낸다. 클라이언트는 Enter를 덮어쓰므로 중복돼도 안전하다.
            foreach (var enter in _playerEnters)
            {
                vision.Players.Remove(enter.CharacterId);
            }

            foreach (var enter in _npcEnters)
            {
                vision.Npcs.Remove(enter.NpcId);
            }
        }

        if (!EmitDeltas(viewer, tick, sink))
        {
            // 델타를 잃었다면 값이 어긋난 엔티티를 통째로 다시 Enter 하는 것이 가장 단순한 재동기화다.
            foreach (var delta in _playerDeltas)
            {
                vision.Players.Remove(delta.CharacterId);
            }

            foreach (var delta in _npcDeltas)
            {
                vision.Npcs.Remove(delta.NpcId);
            }
        }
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
        if (count <= 0)
        {
            return [];
        }

        var slice = new T[count];
        source.CopyTo(index, slice, 0, count);
        index += count;
        return slice;
    }
}
