/// <summary>
/// 검증이 쓸 로컬 Redis 주소. 기본은 127.0.0.1:6379이고, 그 포트가 이미 다른 Redis에 잡혀 있는
/// 개발 머신에서는 MMORPG_REDIS로 바꿔 쓸 수 있다. 실행 스크립트도 같은 환경 변수를 본다.
/// </summary>
internal static class LocalRedis
{
    public static string Endpoint => Environment.GetEnvironmentVariable("MMORPG_REDIS") is { Length: > 0 } value
        ? value
        : "127.0.0.1:6379";
}
