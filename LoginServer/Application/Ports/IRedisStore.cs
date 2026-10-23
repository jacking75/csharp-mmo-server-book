using System;
using System.Threading.Tasks;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IRedisStore
{
    Task<ErrorCode> SetAccountInfo(Int64 accountId, String token);

    /// <summary>로그아웃. 로그인 토큰(세션)을 지워 이후 요청이 인증되지 않게 한다.</summary>
    Task<ErrorCode> RevokeAccountInfo(Int64 accountId);

    Task<UserInfo> ValidAuthToken(Int64 accountId, String tokenValue);

    Task<bool> TryAcquireRequestLockAsync(Int64 accountId, String ownerToken);

    Task ReleaseRequestLockAsync(Int64 accountId, String ownerToken);

    Task<ErrorCode> IssueFieldTicketAsync(UserInfo userInfo, String ticket);

    Task<ErrorCode> SetChangeUserInfo(Int64 accountId, UserInfo userInfo);

    /// <summary>이 계정이 지금 잠겨 있는가. 잠겨 있으면 비밀번호를 확인하지도 않는다.</summary>
    Task<Boolean> IsLoginLockedAsync(String email);

    /// <summary>로그인 실패를 한 번 센다. 잠금 기준을 넘겼으면 true를 돌려준다.</summary>
    Task<Boolean> RecordLoginFailureAsync(String email);

    /// <summary>로그인에 성공했다. 세어 둔 실패를 지운다.</summary>
    Task ClearLoginFailuresAsync(String email);

    /// <summary>
    /// 이 계정을 지금 월드에 들여보낼 수 있는가.
    ///
    /// 정원이 남았고 줄도 없으면 바로 통과한다. 아니면 줄에 세우고 순번을 돌려준다 —
    /// 이미 서 있던 계정은 순번을 잃지 않는다. 판정은 Redis 안에서 한 번에 끝나므로
    /// 로그인 서버를 여러 대 띄워도 같은 줄을 본다.
    /// </summary>
    Task<QueueAdmission> TryAdmitAsync(Int32 worldId, Int64 accountId, Int32 capacity);

    /// <summary>계정당 대기열 SSE 스트림 하나를 잡고, 연결이 살아 있는 동안 갱신한다.</summary>
    Task<Boolean> TryAcquireQueueStreamAsync(Int64 accountId, String owner);
    Task<Boolean> RenewQueueStreamAsync(Int64 accountId, String owner);
    Task ReleaseQueueStreamAsync(Int64 accountId, String owner);
}

/// <summary>대기열 판정 결과. 통과했으면 <see cref="Position"/> 은 0이다.</summary>
public readonly record struct QueueAdmission(Boolean Admitted, Int32 Position);
