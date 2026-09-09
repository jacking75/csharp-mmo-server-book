namespace SharedObservability;

// 6개 서버가 공통으로 쓰는 로그 속성 이름.
// 토큰·비밀번호·해시는 어떤 이름으로도 로그에 넣지 않는다.
public static class LogFields
{
    // 서버 간 요청 상관 ID. 이름이 RequestId가 아닌 이유는 그 이름이 이미 두 번 쓰이기 때문이다.
    // ASP.NET Core가 TraceIdentifier를 RequestId 스코프로 넣고, DBWorker 리포지토리는 멱등 영수증 ID를 RequestId로 남긴다.
    public const string CorrelationId = "CorrelationId";

    public const string ServiceName = "ServiceName";
    public const string WorldId = "WorldId";
    public const string AccountId = "AccountId";
    public const string CharacterId = "CharacterId";
    public const string AdmissionId = "AdmissionId";
}
