using System;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 입장의 수명: 시작 → 활성화 → (끊김 → 재개) → 퇴장.
public sealed partial class FieldAdmissionProcessor
{
    public void Begin(string sessionId, ConnectedUser user)
    {
        if (user is null)
        {
            return;
        }

        // 로그아웃한 자리가 인스턴스 맵이면 다시 들어올 때도 자리를 배정받아야 한다.
        // 자리가 하나도 없으면 입장을 시작하지 않는다 — 시작해 봐야 Field 가 채널 불일치로 거절한다.
        var channelId = ResolveChannel(user.MapId, user);
        if (channelId == 0)
        {
            var full = new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full };
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, string.Empty, full, false)));
            return;
        }

        user = user with { ChannelId = channelId };
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
        if (!_pending.TryAdd(sessionId, command) || !TryQueue(command))
        {
            _pending.TryRemove(sessionId, out _);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, command.AdmissionId, new FieldJoinResponse(), true)));
        }
    }

    /// <summary>
    /// 입장 절차가 끝났다. pending에서 빼기 전에 active에 먼저 넣는다 —
    /// 순서를 반대로 하면 두 곳 어디에도 없는 찰나가 생기고, 그 사이에 도착한 Field 패킷이 버려진다.
    /// 시야 Enter를 한 번 잃으면 Field는 "이미 보냈다"고 기억하므로 그 엔티티는 다시 오지 않는다.
    /// </summary>
    /// <summary>
    /// 입장 절차가 끝났고 클라이언트도 입장 응답을 받았다. 이제부터 Field가 보내는 월드 상태를 내보낸다.
    ///
    /// pending에서 빼기 전에 active에 먼저 넣는다 — 순서를 반대로 하면 두 곳 어디에도 없는 찰나가 생긴다.
    /// 그리고 Field에게 시야를 처음부터 다시 보내라고 알린다. 입장 절차가 끝나기 전에 Field가 만든 시야는
    /// 내보내지 않고 버렸으므로, 이 한 번의 요청이 그 공백을 메운다.
    /// </summary>
    public void Activate(string sessionId, string admissionId)
    {
        if (!_pending.TryGetValue(sessionId, out var command) || command.AdmissionId != admissionId)
        {
            return;
        }

        _active.TryAdd(sessionId, command);
        _pending.TryRemove(sessionId, out _);

        // 접속 표시는 여기서 바로 건다. 갱신 주기(기본 5초)를 기다리면 그동안 이 사람은
        // 다른 Gateway 에게 "접속 중이 아님"으로 보이고, 파티 초대나 친구 목록이 그를 놓친다.
        _tokens.MarkOnline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
        TryQueue(command with { Kind = FieldAdmissionKind.VisionReset });
    }

    /// <summary>
    /// 연결이 끊겼다. 입장까지 마친 세션은 바로 내보내지 않고 잠시 붙잡아 둔다.
    ///
    /// 지하철·엘리베이터에서 끊긴 것과 게임을 그만둔 것을 서버는 구분할 수 없다. 그래서 캐릭터를
    /// <see cref="GatewayOptions.ResumeGraceSeconds"/> 동안 월드에 남겨 두고, 그 안에 재개 토큰을 들고
    /// 돌아오면 로그인부터 다시 하지 않아도 되게 한다. 그동안 Field lease와 Redis 계정 락을 계속 갱신해
    /// 남이 이 계정으로 들어오지 못하게 막는다.
    ///
    /// 아직 입장 중이던(pending) 세션은 붙잡을 상태가 없으므로 예전대로 바로 정리한다.
    /// </summary>
    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var pending))
        {
            EnqueueLeave(pending);
            return;
        }

        if (!_active.TryRemove(sessionId, out var command))
        {
            return;
        }

        if (_options.ResumeGraceSeconds <= 0 || command.ResumeToken.Length == 0)
        {
            EnqueueLeave(command);
            return;
        }

        _detached[command.ResumeToken] = new DetachedAdmission(command, _time.GetTimestamp());
    }

    /// <summary>
    /// 재개 토큰을 들고 돌아온 클라이언트에게 원래 입장을 돌려준다.
    /// 실제 재결합(Field의 세션 ID 교체)은 작업 스레드가 하고, 결과는 입장 때와 같은 경로로 돌아온다.
    /// </summary>
    public bool TryBeginResume(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        if (string.IsNullOrEmpty(resumeToken))
        {
            return false;
        }

        // 내가 붙잡고 있던 것이 아니면, 내려간 Gateway 가 남긴 기록을 집어 이어받는다.
        if (!_detached.TryRemove(resumeToken, out var detached))
        {
            return TryBeginHandover(sessionId, accountId, resumeToken, out user);
        }

        if (detached.Command.User.AccountId != accountId)
        {
            // 남의 토큰이다. 원래 주인의 자리는 그대로 둔다.
            _detached[resumeToken] = detached;
            return false;
        }

        var resumed = detached.Command with { SessionId = sessionId, Kind = FieldAdmissionKind.Resume };
        if (!_pending.TryAdd(sessionId, resumed) || !TryQueue(resumed))
        {
            _pending.TryRemove(sessionId, out _);
            _detached[resumeToken] = detached;
            return false;
        }

        user = resumed.User;
        return true;
    }

    /// <summary>
    /// 내려간 Gateway 가 남긴 입장을 이어받는다.
    ///
    /// 기록은 한 번만 집힌다(GETDEL). 그래서 같은 재개 토큰으로 두 Gateway 가 동시에 들어와도
    /// 한쪽만 이어받고 나머지는 평범한 "재개 거절"이 된다.
    /// </summary>
    private bool TryBeginHandover(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        var record = _handover.Take(_options.WorldId, resumeToken);
        if (record is null || record.AccountId != accountId || record.WorldId != _options.WorldId)
        {
            return false;
        }

        var taken = new ConnectedUser(record.AccountId, record.CharacterId, record.NickName, record.WorldId,
            record.ChannelId, record.MapId, record.AccountOwnerToken);
        var command = new FieldAdmissionCommand(sessionId, record.AdmissionId, taken, FieldAdmissionKind.Resume,
            record.RouteEpoch, resumeToken, record.PreviousGatewayInstanceId);
        if (!_pending.TryAdd(sessionId, command) || !TryQueue(command))
        {
            _pending.TryRemove(sessionId, out _);
            return false;
        }

        _logger.LogInformation("Gateway handover accepted. Account={AccountId} Character={CharacterId} From={PreviousGateway}",
            record.AccountId, record.CharacterId, record.PreviousGatewayInstanceId);
        user = taken;
        return true;
    }

    public bool BeginLeave(string sessionId)
    {
        if (!_active.TryRemove(sessionId, out var command))
        {
            return false;
        }

        return EnqueueLeave(command);
    }

    /// <summary>이 채널의 Field 링크가 끊겼다. 그 채널에 서 있던 사람만 정리한다.</summary>
    public void CloseChannel(int mapId, int channelId)
    {
        var activeInChannel = _active
            .Where(entry => entry.Value.User.MapId == mapId && entry.Value.User.ChannelId == channelId)
            .ToArray();
        foreach (var entry in activeInChannel)
        {
            _active.TryRemove(entry.Key, out _);
            _tokens.Release(entry.Value.User.AccountId, entry.Value.User.AccountOwnerToken);
            _connections.Close(entry.Key);
        }

        // 채널이 통째로 사라졌으면 돌아올 자리도 없다. 붙잡아 둔 입장을 놓아 준다.
        var detachedInChannel = _detached
            .Where(entry => entry.Value.Command.User.MapId == mapId && entry.Value.Command.User.ChannelId == channelId)
            .ToArray();
        foreach (var entry in detachedInChannel)
        {
            if (_detached.TryRemove(entry.Key, out var detached))
            {
                ReleaseDetached(detached.Command);
            }
        }
    }
}
