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
}
