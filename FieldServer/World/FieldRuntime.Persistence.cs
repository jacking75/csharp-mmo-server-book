using FieldServer.Infrastructure;
using SharedProtocol;

namespace FieldServer.World;

// ---- 저장 ------------------------------------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 저장을 DB 스레드에 맡기고, 결과가 돌아오면 캐릭터의 저장 상태(version·진행 중 표시)를 갱신한다.
    /// 끝나면 성공 여부로 <paramref name="done"/>을 부른다.
    /// </summary>
    private void Persist(PlayerState player, PlayerSave save, DbLane lane, Action<bool>? done = null)
        => SendSave(player, save, lane, saved =>
        {
            var succeeded = saved.Result == 0 && saved.Data is not null;
            if (succeeded)
            {
                player.Saved(saved.Data!, save);
            }
            else
            {
                player.SaveFailed();
                _metrics.SaveFailed(saved.Result);
                _logger.LogWarning("Player runtime save failed. Character={CharacterId} Result={Result}",
                    player.Admission.CharacterId, saved.Result);
            }

            // 주기 저장 도중 사망·부활했다면 그 결과는 앞 저장에 없으므로, 바로 최신 상태를 한 번 더 보낸다.
            // 이미 월드에서 빠진 캐릭터는 퇴장 절차가 마지막 저장을 맡으므로 여기서 보내지 않는다.
            if (player.UrgentSavePending && IsCurrent(player.Admission.AdmissionId, player) && player.TryBeginSave(out var urgent))
            {
                Persist(player, urgent, DbLane.Save);
            }

            done?.Invoke(succeeded);
        });

    /// <summary>
    /// 저장을 DBWorker에 보낸다. 앞선 저장의 결과를 모르는 채(응답 유실·시간 초과)라면 새 저장보다 <b>먼저 그 저장을 같은 RequestId로</b> 다시 보낸다.
    /// DB가 이미 반영했다면 영수증이 첫 결과(새 버전)를 돌려주어 Field가 버전을 따라잡고, 아니면 이제 반영된다.
    /// 이 확인 없이 새 RequestId로 새 저장을 보내면 DB 버전이 앞서 있어 영구 VersionConflict가 된다.
    /// 같은 캐릭터의 저장은 같은 DB 스레드 줄에 서므로 다시 보낸 것이 언제나 먼저 처리된다.
    /// </summary>
    private void SendSave(PlayerState player, PlayerSave save, DbLane lane, Action<CharacterServiceResponse<RuntimeData>> done)
    {
        var unconfirmed = player.UnconfirmedSave;
        if (unconfirmed is null)
        {
            SendNewSave(player, save, lane, done);
            return;
        }

        _dbWorker.Save(unconfirmed, lane, replayed =>
        {
            if (replayed.Result == 0 && replayed.Data is not null)
            {
                player.AdoptSavedVersion(replayed.Data);
                SendNewSave(player, save with { Version = replayed.Data.StateVersion }, lane, done);
            }
            // 다시 보낸 것도 결과를 모른다. 새 저장을 보내 봐야 버전이 어긋나므로 이번 저장은 보내지 않는다.
            else if (UnknownCharacterResult(replayed.Result))
            {
                done(replayed);
            }
            else
            {
                player.DropUnconfirmedSave();
                SendNewSave(player, save, lane, done);
            }
        });
    }

    private void SendNewSave(PlayerState player, PlayerSave save, DbLane lane, Action<CharacterServiceResponse<RuntimeData>> done)
        => _dbWorker.Save(save, lane, saved =>
        {
            if (UnknownCharacterResult(saved.Result))
            {
                player.RememberUnconfirmedSave(save);
            }

            done(saved);
        });
}
