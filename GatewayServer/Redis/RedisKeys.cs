namespace GatewayServer.Redis;

// 주의: 키 포맷은 같은 Redis를 공유하는 로그인 서버(LoginServer RedisKeyDefs.LoginKey)와 반드시 일치해야 한다.
public static class RedisKeys
{
    public static string Login(long accountId) => $"login:{accountId}";
}
