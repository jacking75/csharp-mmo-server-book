using System;
using System.Threading.Tasks;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IRedisStore
{
    Task<ErrorCode> SetAccountInfo(Int64 accountId, String token);

    Task<UserInfo> ValidAuthToken(Int64 accountId, String tokenValue);

    Task<bool> TryAcquireRequestLockAsync(Int64 accountId, String ownerToken);

    Task ReleaseRequestLockAsync(Int64 accountId, String ownerToken);

    Task<ErrorCode> IssueFieldTicketAsync(UserInfo userInfo, String ticket);

    Task<ErrorCode> SetChangeUserInfo(Int64 accountId, UserInfo userInfo);

    /// <summary>이 계정이 지금 잠겨 있는가. 잠겨 있으면 비밀번호를 확인하지도 않는다(S03).</summary>
    Task<Boolean> IsLoginLockedAsync(String email);

    /// <summary>로그인 실패를 한 번 센다. 잠금 기준을 넘겼으면 true를 돌려준다.</summary>
    Task<Boolean> RecordLoginFailureAsync(String email);

    /// <summary>로그인에 성공했다. 세어 둔 실패를 지운다.</summary>
    Task ClearLoginFailuresAsync(String email);
}
