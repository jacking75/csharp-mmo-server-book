using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using GatewayServer.Redis;

namespace GatewayServer.Handlers;

// 정상 종료: 입장을 다른 Gateway 에게 넘기거나 Field 에 반납하고 끝날 때까지 기다린다.
public sealed partial class FieldAdmissionProcessor
{
    /// <summary>
    /// 종료 절차. 접속자에게 안내를 보내고, 입장을 Field에 반납한 뒤 처리가 끝날 때까지 기다린다.
    ///
    /// 반납(<see cref="FieldAdmissionKind.Leave"/>)은 Field의 <c>/internal/field/leave</c>를 부르고,
    /// 그 안에서 캐릭터가 저장되고 writer lease가 풀린다. 그래서 여기서 기다리지 않고 프로세스를 내리면
    /// 저장이 끝나기 전에 작업 스레드가 죽는다 — 기다리는 것이 이 메서드의 요점이다.
    /// </summary>
    /// <param name="notify">
    /// 접속자 한 명에게 안내 패킷을 보낸다. 두 번째 인자가 true 이면 "다른 Gateway 로 다시 붙어라"이고,
    /// false 이면 예전과 같은 "서버가 내려간다"이다. 실제 전송은 Gateway 쪽이 한다.
    /// </param>
    public async Task DrainAsync(Action<string, bool> notify, CancellationToken token)
    {
        var handedOver = new List<FieldAdmissionCommand>();

        var drained = DrainActive(notify, handedOver);
        DrainDetached(handedOver);

        drained += await WaitForHandoverAsync(handedOver, token);

        while (Volatile.Read(ref _pendingLeaves) > 0 && !token.IsCancellationRequested)
        {
            await Task.Delay(50, token);
        }

        _logger.LogInformation("Gateway admissions drained. Sessions={Count} HandedOver={HandedOver} Remaining={Remaining}",
            drained, handedOver.Count, Volatile.Read(ref _pendingLeaves));
    }

    /// <summary>접속 중인 입장을 넘기거나 반납한다. 반납 작업을 큐에 넣은 수를 돌려준다.</summary>
    private int DrainActive(Action<string, bool> notify, List<FieldAdmissionCommand> handedOver)
    {
        var drained = 0;
        foreach (var sessionId in _active.Keys.ToArray())
        {
            if (!_active.TryRemove(sessionId, out var command))
            {
                continue;
            }

            // 이어받을 수 있으면 캐릭터를 월드에 그대로 둔 채 넘긴다. 저장도 재입장도 없다.
            if (TrySaveHandover(command))
            {
                notify(sessionId, true);
                _connections.Close(sessionId);
                handedOver.Add(command);
                continue;
            }

            notify(sessionId, false);
            if (EnqueueLeave(command))
            {
                drained++;
            }
            else
            {
                _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
            }
        }

        return drained;
    }

    // 끊긴 채 돌아오기를 기다리던 입장도 같이 넘긴다. 알릴 상대가 없을 뿐 사정은 같다.
    private void DrainDetached(List<FieldAdmissionCommand> handedOver)
    {
        foreach (var resumeToken in _detached.Keys.ToArray())
        {
            if (!_detached.TryRemove(resumeToken, out var detached))
            {
                continue;
            }

            if (TrySaveHandover(detached.Command))
            {
                handedOver.Add(detached.Command);
            }
            else
            {
                ReleaseDetached(detached.Command);
            }
        }
    }

    /// <summary>이 입장을 다른 Gateway 가 이어받을 수 있게 Redis 에 남긴다.</summary>
    private bool TrySaveHandover(FieldAdmissionCommand command)
        => _options.ResumeGraceSeconds > 0 && command.ResumeToken.Length > 0
        && _handover.Save(_options.WorldId, command.ResumeToken, new HandoverRecord
        {
            AccountId = command.User.AccountId,
            CharacterId = command.User.CharacterId,
            NickName = command.User.NickName,
            WorldId = command.User.WorldId,
            ChannelId = command.User.ChannelId,
            MapId = command.User.MapId,
            AdmissionId = command.AdmissionId,
            RouteEpoch = command.RouteEpoch,
            AccountOwnerToken = command.User.AccountOwnerToken,
            PreviousGatewayInstanceId = _gatewayInstanceId,
        });

    /// <summary>
    /// 넘긴 입장이 실제로 이어받힐 때까지 lease 를 계속 밀어 준다.
    ///
    /// 이것이 없으면 종료하는 순간 갱신이 멈추고, Field 가 lease 시한(기본 15초) 뒤에 캐릭터를 걷어간다 —
    /// 기록만 남고 이어받을 것이 없어진다. 이어받힌 입장은 <b>갱신이 거절되는 것</b>으로 알아차린다.
    /// Field 가 주인을 바꿨으므로 옛 주인의 갱신은 그때부터 통하지 않는다.
    ///
    /// 시한 안에 아무도 집어 가지 않은 것은 기록을 지우고 예전처럼 정식으로 내보낸다 —
    /// 그러지 않으면 캐릭터가 저장되지 않은 채로 남는다.
    /// </summary>
    private async Task<int> WaitForHandoverAsync(List<FieldAdmissionCommand> handedOver, CancellationToken token)
    {
        var deadline = _time.GetTimestamp();
        var wait = TimeSpan.FromSeconds(Math.Clamp(_options.HandoverWaitSeconds, 0, 30));
        while (handedOver.Count > 0 && _time.GetElapsedTime(deadline) < wait && !token.IsCancellationRequested)
        {
            await Task.Delay(250, token);
            handedOver.RemoveAll(IsTakenOver);
        }

        var drained = 0;
        foreach (var command in handedOver)
        {
            _handover.Discard(_options.WorldId, command.ResumeToken);
            if (EnqueueLeave(command))
            {
                drained++;
            }
            else
            {
                _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
            }
        }

        return drained;
    }

    /// <summary>lease 를 밀어 본다. 거절되면 다른 Gateway 가 이어받은 것이다.</summary>
    private bool IsTakenOver(FieldAdmissionCommand command)
    {
        if (RenewOne(command) && _tokens.Renew(command.User.AccountId, command.User.AccountOwnerToken))
        {
            return false;
        }

        _logger.LogInformation("Admission taken over by another Gateway. Character={CharacterId}", command.User.CharacterId);
        return true;
    }
}
