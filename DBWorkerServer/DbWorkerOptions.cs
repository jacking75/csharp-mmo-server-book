using SharedProtocol;

namespace DBWorkerServer;

public sealed class DbWorkerOptions
{
    public int WorldId { get; set; }
    /// <summary>
    /// 이 서버를 부를 수 있는 쪽과 그 키(P02). 넷이 각각 다른 키를 쓴다 —
    /// 하나가 새도 나머지 셋은 그대로다. 설정 경로는 <c>DBWorker:InternalKeys:{역할}</c> 이다.
    /// </summary>
    public InternalKeyRing AcceptedKeys { get; set; } = InternalKeyRing.FromPairs([]);
    public int WriterLeaseSeconds { get; set; } = 20;

    /// <summary>인벤토리에 들어갈 수 있는 아이템 칸 수. 가득 차면 드롭이 버려진다(G05).</summary>
    public int InventoryCapacity { get; set; } = 64;

    /// <summary>랭킹(C06)이 쓰는 Redis 주소. 다른 서버와 같은 인스턴스를 본다. 등록소(X02)도 같은 Redis 를 쓴다.</summary>
    public string Redis { get; set; } = string.Empty;

    /// <summary>다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름(X02).</summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// 멱등 영수증을 며칠 보관하는가(P06). 0 이하이면 지우지 않는다.
    ///
    /// 이 값은 기술이 아니라 <b>정책</b>이 정한다 — "정산·고객 지원 문의에 며칠까지 답하는가"이다.
    /// 중복 요청을 막는 데 필요한 시간은 몇 초뿐이고, 나머지는 전부 그 질문에 답하기 위한 것이다.
    /// 기본 14일의 근거와 정리 방식은 <see cref="OperationReceiptCleanup"/> 에 있다.
    /// </summary>
    public int OperationReceiptRetentionDays { get; set; } = 14;

    /// <summary>영수증 정리를 도는 주기(분). 게임 요청과 다투지 않도록 넉넉히 잡는다.</summary>
    public int OperationReceiptCleanupIntervalMinutes { get; set; } = 60;

    public void Validate()
    {
        AcceptedKeys.RequireCallers("DBWorker:InternalKeys", "gateway", "field", "npc", "character-info", InternalSecurity.OperatorRole);
        if (WorldId <= 0 || WriterLeaseSeconds is < 5 or > 120
            || InventoryCapacity is < 1 or > 1000 || string.IsNullOrWhiteSpace(Redis) || string.IsNullOrWhiteSpace(AdvertiseHost)
            || OperationReceiptRetentionDays > 3650 || OperationReceiptCleanupIntervalMinutes is < 1 or > 1440)
            throw new InvalidOperationException("DBWorker configuration is invalid.");
    }
}
