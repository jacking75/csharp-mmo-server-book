using System;
using System.Text.Json;
using System.Threading.Tasks;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Infrastructure.Redis;

// 로그인 세션과 입장 티켓.
public sealed partial class RedisStore
{
    private const string SetLoginScript =
        "local session=cjson.decode(ARGV[1]); session.LoginGeneration=ARGV[2]; "
        + "redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3]); "
        + "redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]); "
        + "return 1";

    private const string IssueTicketScript =
        "if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end; "
        + "redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2]); "
        + "return 1";

    public async Task<ErrorCode> SetAccountInfo(long accountId, string token)
    {
        try
        {
            // Redis에는 토큰 원문이 아니라 해시만 둔다. Redis를 읽을 수 있는 쪽이 남의 토큰으로 로그인하지 못하게 한다.
            var user = new UserInfo { AccountId = accountId, AuthToken = TokenHash(token) };
            var generation = Guid.NewGuid().ToString("N");
            user.LoginGeneration = generation;

            await _connection.GetDatabase().ScriptEvaluateAsync(SetLoginScript,
                [RedisKeyDefs.LoginKey(accountId), AccountKeys.LoginGeneration(accountId)],
                [JsonSerializer.Serialize(user), generation, (long)_tokenLifetime.TotalSeconds]);
            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Login session save failed. AccountId={AccountId}", accountId);
            return ErrorCode.LoginFailSetAuthToken;
        }
    }

    /// <summary>
    /// 로그아웃. 세션과 세대 키를 함께 지운다. 세대 키가 사라지면 이미 발급된 티켓의 세대도 더는 맞지 않는다.
    /// 지우지 못하면 토큰이 살아 있으므로 실패를 호출자에게 알린다.
    /// </summary>
    public async Task<ErrorCode> RevokeAccountInfo(long accountId)
    {
        try
        {
            await _connection.GetDatabase().KeyDeleteAsync([RedisKeyDefs.LoginKey(accountId), AccountKeys.LoginGeneration(accountId)]);
            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Login session revoke failed. AccountId={AccountId}", accountId);
            return ErrorCode.LogoutFailException;
        }
    }

    public async Task<UserInfo> ValidAuthToken(long accountId, string token)
    {
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(RedisKeyDefs.LoginKey(accountId));
            if (!value.HasValue)
            {
                return null;
            }

            var user = JsonSerializer.Deserialize<UserInfo>(value.ToString());
            // 저장된 값은 해시다. 객체에는 해시를 그대로 두어야 이후 SetChangeUserInfo 가 원문을 다시 쓰지 않는다.
            return user is not null && !string.IsNullOrEmpty(token) && HashMatches(user.AuthToken, token) ? user : null;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Login session lookup failed. AccountId={AccountId}", accountId);
            return null;
        }
    }

    public async Task<ErrorCode> IssueFieldTicketAsync(UserInfo user, string ticket)
    {
        try
        {
            var payload = string.Join('|',
                user.AccountId, user.LoginGeneration, user.CharacterId, user.WorldId, user.FieldChannelNum, user.MapId,
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user.NickName)));

            var result = await _connection.GetDatabase().ScriptEvaluateAsync(IssueTicketScript,
                [
                    AccountKeys.LoginGeneration(user.AccountId),
                    AccountKeys.FieldTicket(ticket),
                    AccountKeys.OnlineAccount(user.AccountId),
                ],
                [payload + "|" + _ticketSigner.Sign(payload), ExpiryTimes.FieldTicketSeconds]);
            return (long)result == 1 ? ErrorCode.None : ErrorCode.DuplicatedLogin;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Field ticket issuance failed. AccountId={AccountId}", user.AccountId);
            return ErrorCode.LoginFailSetAuthToken;
        }
    }

    public async Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo user)
    {
        try
        {
            await _connection.GetDatabase().StringSetAsync(
                RedisKeyDefs.LoginKey(accountId), JsonSerializer.Serialize(user), _tokenLifetime);
            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Login session update failed. AccountId={AccountId}", accountId);
            return ErrorCode.LoginFailSetAuthToken;
        }
    }
}
