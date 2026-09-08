using SharedProtocol;
using FieldServer.Infrastructure;

namespace FieldServer.World;

public sealed class PlayerState(FieldJoinRequest admission, RuntimeData runtime)
{
    public const int MaxHitPoints = 100;

    public FieldJoinRequest Admission { get; } = admission;
    public int Hp { get; private set; } = MaxHitPoints;
    public long RouteEpoch { get; } = admission.RouteEpoch;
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
    public long LastSuccessfulSaveTimestamp { get; private set; } = Environment.TickCount64;
    public bool MovementBlocked { get; private set; }
    public bool Transferring { get; private set; }
    public bool Saving { get; private set; }
    public EquipmentStateData Equipment { get; private set; } = runtime.Equipment ?? new EquipmentStateData { CharacterId = admission.CharacterId };
    public PlayerAppearance Appearance => Equipment.Appearance;
    private long _inputWindowStart;
    private int _inputCount;
    private int _inputViolations;

    public bool SetInput(MoveInput input, long timestamp)
    {
        if (MovementBlocked || Transferring || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1 || input.Sequence <= LastInputSequence) return false;
        if (timestamp - _inputWindowStart >= 1000) { _inputWindowStart = timestamp; _inputCount = 0; }
        if (++_inputCount > 30)
        {
            if (++_inputViolations >= 3) MovementBlocked = true;
            return false;
        }
        LastInputSequence = input.Sequence; DirectionX = input.DirectionX; DirectionY = input.DirectionY; LastInputTimestamp = timestamp;
        return true;
    }

    public void MoveTo(float x, float y) { X = x; Y = y; Dirty = true; }
    public void ApplyDamage(int damage, float respawnX, float respawnY)
    {
        Hp = Math.Max(0, Hp - damage);
        if (Hp == 0) { Hp = MaxHitPoints; MoveTo(respawnX, respawnY); }
    }
    public bool TryBeginSave(out PlayerSave save)
    {
        save = default!;
        if (Saving) return false;
        Saving = true;
        save = CreateSave();
        return true;
    }
    public void Saved(RuntimeData runtime, PlayerSave saved)
    {
        StateVersion = runtime.StateVersion;
        if (X == saved.X && Y == saved.Y && MapId == saved.MapId) Dirty = false;
        Saving = false;
        LastSuccessfulSaveTimestamp = Environment.TickCount64;
    }
    public void SaveFailed() { Saving = false; if (Environment.TickCount64 - LastSuccessfulSaveTimestamp >= 10_000) MovementBlocked = true; }
    public void ChangeEquipment(EquipmentStateData equipment) => Equipment = equipment;
    public bool BeginTransfer() { if (Transferring) return false; Transferring = true; return true; }
    public void CancelTransfer() => Transferring = false;
    public PlayerSave CreateSave(int mapId, float x, float y) => new(Admission.WorldId, Admission.CharacterId, $"field:{Admission.GatewayInstanceId}:{Admission.AdmissionId}", OwnerEpoch, StateVersion, mapId, x, y);
    public PlayerSave CreateSave() => new(Admission.WorldId, Admission.CharacterId, $"field:{Admission.GatewayInstanceId}:{Admission.AdmissionId}", OwnerEpoch, StateVersion, MapId, X, Y);
    public EquipmentSaveRequest CreateEquipmentSave(ChangeEquipmentRequest request) => new()
    {
        WorldId = Admission.WorldId,
        CharacterId = Admission.CharacterId,
        CommandId = request.CommandId,
        OwnerId = $"field:{Admission.GatewayInstanceId}:{Admission.AdmissionId}",
        OwnerEpoch = OwnerEpoch,
        Slot = request.Slot,
        CharacterItemId = request.CharacterItemId,
        ExpectedVersion = request.ExpectedVersion,
    };
    public PlayerSnapshot Snapshot() => new() { CharacterId = Admission.CharacterId, NickName = Admission.NickName, X = X, Y = Y, LastProcessedInputSequence = LastInputSequence, Appearance = Appearance, Hp = Hp, MaxHp = MaxHitPoints };
}
