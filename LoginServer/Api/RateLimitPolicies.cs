namespace LoginServer.Api;

/// <summary>유입 제한 정책 이름(S03). 컨트롤러의 [EnableRateLimiting]과 Program.cs가 같은 값을 봐야 한다.</summary>
public static class RateLimitPolicies
{
    /// <summary>인증 전 경로 — 계정 생성과 로그인.</summary>
    public const string Auth = "auth";
    public const string QueueStream = "queue-stream";
}
