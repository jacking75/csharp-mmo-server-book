using SharedProtocol;
using FieldServer.Infrastructure;

namespace FieldServer.World;

// 주기 저장의 차례, 진행 중인 저장 표시, 결과를 모르는 저장의 재전송, 저장 요청 만들기.
public sealed partial class PlayerState
{
    public bool TryBeginSave(out PlayerSave save)
    {
        save = default!;
        if (Saving)
        {
            return false;
        }

        Saving = true;
        UrgentSavePending = false;
        save = CreateSave();
        return true;
    }

    /// <summary>진행 중인 저장이 끝난 뒤 한 번 더 저장해야 하는 사건 상태인가.</summary>
    public bool UrgentSavePending { get; private set; }

    public void RequestUrgentSave() => UrgentSavePending = true;

    public bool IsSaveDue(long timestamp) => _time.GetElapsedTime(_saveAnchorTimestamp, timestamp) >= _saveDelay;

    public void ScheduleSave(long timestamp, TimeSpan delay)
    {
        _saveAnchorTimestamp = timestamp;
        _saveDelay = delay;
    }

    /// <summary>
    /// 첫 저장까지의 간격을 캐릭터 번호로 정한다. 연속 번호가 뭉치지 않도록 곱셈 해시를 쓴다.
    /// </summary>
    public static TimeSpan SaveOffset(long characterId, TimeSpan interval)
    {
        var intervalMilliseconds = (ulong)interval.TotalMilliseconds;
        var spread = ((ulong)characterId * 2654435761UL) % intervalMilliseconds;
        return TimeSpan.FromMilliseconds(spread);
    }

    /// <summary>
    /// 보냈지만 DB에 반영됐는지 모르는 저장(응답 유실·시간 초과). 다음 저장 전에 <b>같은 RequestId·같은 내용으로</b> 먼저 다시 보낸다 —
    /// 반영됐다면 영수증이 첫 결과(새 버전)를 돌려주어 <see cref="StateVersion"/>을 따라잡고, 반영되지 않았다면 이제 반영된다.
    /// 새 RequestId로 새 저장을 보내면 이미 오른 DB 버전과 어긋나 영구 VersionConflict가 된다.
    /// </summary>
    public PlayerSave? UnconfirmedSave { get; private set; }

    public void RememberUnconfirmedSave(PlayerSave save) => UnconfirmedSave = save;

    /// <summary>다시 보낸 저장이 확정되어 DB의 버전을 받아들인다. 진행 중인 저장 표시(<see cref="Saving"/>)는 건드리지 않는다.</summary>
    public void AdoptSavedVersion(RuntimeData runtimeData)
    {
        StateVersion = runtimeData.StateVersion;
        UnconfirmedSave = null;
    }

    /// <summary>다시 보낸 저장이 확정적으로 거절됐다(예: 버전 충돌). 더 보낼 이유가 없다.</summary>
    public void DropUnconfirmedSave() => UnconfirmedSave = null;

    public void Saved(RuntimeData runtimeData, PlayerSave saved)
    {
        UnconfirmedSave = null;
        StateVersion = runtimeData.StateVersion;

        if (X == saved.X && Y == saved.Y && MapId == saved.MapId && Hp == saved.Hp && DeadAtUnixMs == saved.DeadAtUnixMs)
        {
            Dirty = false;
        }

        Saving = false;
        _lastSuccessfulSaveTimestamp = _time.GetTimestamp();
    }

    public void SaveFailed()
    {
        Saving = false;
        if (_time.GetElapsedTime(_lastSuccessfulSaveTimestamp) >= SaveFailureLimit)
        {
            MovementBlocked = true;
        }
    }

    /// <summary>월드 상태를 한 묶음으로 읽으므로 로직 스레드에서만 부른다.</summary>
    public PlayerSave CreateSave(int mapId, float x, float y) => new(
        Admission.WorldId, Admission.CharacterId, OwnerIdOf(Admission.AdmissionId), OwnerEpoch, StateVersion,
        mapId, x, y, Hp, DeadAtUnixMs, Guid.NewGuid().ToString("N"));

    public PlayerSave CreateSave() => CreateSave(MapId, X, Y);

    public EquipmentSaveRequest CreateEquipmentSave(ChangeEquipmentRequest request) => new()
    {
        WorldId = Admission.WorldId,
        CharacterId = Admission.CharacterId,
        CommandId = request.CommandId,
        OwnerId = OwnerIdOf(Admission.AdmissionId),
        OwnerEpoch = OwnerEpoch,
        Slot = request.Slot,
        CharacterItemId = request.CharacterItemId,
        ExpectedVersion = request.ExpectedVersion,
    };
}
