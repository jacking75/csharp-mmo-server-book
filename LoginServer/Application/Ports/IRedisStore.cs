using System;
using System.Threading.Tasks;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IRedisStore
{
    Task<ErrorCode> SetAccountInfo(Int64 accountId, String token);

    Task<UserInfo> ValidAuthToken(Int64 accountId, String tokenValue);

    Task<bool> SetNxAsync(String key);

    Task<bool> DelNxAsync(String key);

    Task<ErrorCode> SetChangeUserInfo(Int64 accountId, UserInfo userInfo);
}
