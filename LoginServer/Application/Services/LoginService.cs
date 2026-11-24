using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Application.Services;

public class LoginService
{
    private readonly IAccountRepository _accounts;
    private readonly IRedisStore _redis;
    private readonly ClientAccessOptions _access;
    private readonly ServiceGate _gate;
    private readonly ILogger<LoginService> _logger;

    public LoginService(IAccountRepository accounts, IRedisStore redis, ClientAccessOptions access, ServiceGate gate,
        ILogger<LoginService> logger)
    {
        _accounts = accounts;
        _redis = redis;
        _access = access;
        _gate = gate;
        _logger = logger;
    }

    public async Task<LoginResult> LoginAsync(String email, String password, String clientVersion)
    {
        // 버전이 낮은 클라이언트는 계정을 확인하기도 전에 돌려보낸다.
        // 자료가 바뀐 뒤의 옛 클라이언트를 들여보내면 화면이 틀린 채로 놀게 되고, 그 사실을 아무도 모른다.
        if (!_access.AcceptsClientVersion(clientVersion))
        {
            _logger.LogInformation("[Login] outdated client rejected. Version={ClientVersion} Minimum={Minimum}",
                clientVersion, _access.MinimumClientVersion);
            return new LoginResult { Result = ErrorCode.ClientUpdateRequired, ClientUpdateUrl = _access.ClientUpdateUrl };
        }

        // 화이트리스트 없는 점검이면 계정을 확인할 이유가 없다. 여기서 막으면 PBKDF2도 돌지 않는다.
        var maintenance = await _gate.CheckBeforeIdentityAsync();
        if (maintenance != ErrorCode.None)
        {
            return new LoginResult { Result = maintenance };
        }

        // 잠긴 계정은 해시 계산조차 하지 않는다. PBKDF2 60만 회는 일부러 비싼 연산이라
        // 그것을 계속 돌리게 두면 잠금이 오히려 자원 소모 통로가 된다.
        if (await _redis.IsLoginLockedAsync(email))
        {
            _logger.LogWarning("[Login] locked account attempted. Email: {Email}", LogMask.Fingerprint(email));
            return new LoginResult { Result = ErrorCode.LoginFailLocked };
        }

        var (errorCode, accountId) = await _accounts.VerifyAccount(email, password);
        if (errorCode != ErrorCode.None)
        {
            var locked = await _redis.RecordLoginFailureAsync(email);
            return new LoginResult { Result = locked ? ErrorCode.LoginFailLocked : errorCode };
        }

        await _redis.ClearLoginFailuresAsync(email);

        // 계정을 알아낸 뒤에야 점검 화이트리스트와 제재를 판정할 수 있다.
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None)
        {
            _logger.LogInformation("[Login] blocked. AccountId: {AccountId} Reason: {Reason}", accountId, gate);
            return new LoginResult { Result = gate };
        }

        var authToken = Security.CreateAuthToken();

        errorCode = await _redis.SetAccountInfo(accountId, authToken);
        if (errorCode != ErrorCode.None)
        {
            return new LoginResult { Result = errorCode };
        }

        _logger.LogInformation("[Login] Email: {Email}, AccountId: {AccountId}", LogMask.Fingerprint(email), accountId);

        return new LoginResult { Result = ErrorCode.None, AccountId = accountId, AuthToken = authToken };
    }
}
