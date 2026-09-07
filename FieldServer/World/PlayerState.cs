using SharedProtocol;
using FieldServer.Infrastructure;

namespace FieldServer.World;

public sealed class PlayerState(FieldJoinRequest admission, RuntimeData runtime)
{
    public FieldJoinRequest Admission { get; } = admission;
    public long StateVersion { get; private set; } = runtime.StateVersion;
    public long OwnerEpoch { get; } = runtime.OwnerEpoch;
    public int MapId { get; private set; } = runtime.MapId;
    public float X { get; private set; } = runtime.PositionX;
    public float Y { get; private set; } = runtime.PositionY;
    public uint LastInputSequence { get; private set; }
    public sbyte DirectionX { get; private set; }
    public sbyte DirectionY { get; private set; }
    public long LastInputTimestamp { get; private set; }
    public bool Dirty { get; private set; }

    public bool SetInput(MoveInput input, long timestamp)
    {
        if (input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1 || input.Sequence <= LastInputSequence) return false;
        LastInputSequence = input.Sequence; DirectionX = input.DirectionX; DirectionY = input.DirectionY; LastInputTimestamp = timestamp;
        return true;
    }

    public void MoveTo(float x, float y) { X = x; Y = y; Dirty = true; }
    public void Saved(RuntimeData runtime) { StateVersion = runtime.StateVersion; Dirty = false; }
    public PlayerSave CreateSave() => new(Admission.WorldId, Admission.CharacterId, $"field:{Admission.GatewayInstanceId}:{Admission.AdmissionId}", OwnerEpoch, StateVersion, MapId, X, Y);
    public PlayerSnapshot Snapshot() => new() { CharacterId = Admission.CharacterId, NickName = Admission.NickName, X = X, Y = Y, LastProcessedInputSequence = LastInputSequence };
}
