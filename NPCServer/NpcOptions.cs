using SharedProtocol;

namespace NPCServer;

public sealed class NpcOptions
{
    public int WorldId { get; set; }
    public string DbWorkerUrl { get; set; } = string.Empty;
    public string InternalKey { get; set; } = string.Empty;
    /// <summary>배포 도구가 정상 종료를 요청할 때 수용할 키(R09).</summary>
    public InternalKeyRing AcceptedKeys { get; set; } = InternalKeyRing.FromPairs([]);

    /// <summary>등록소가 쓰는 Redis 주소(X02). NPCServer 도 자기 주소를 알리고 DBWorker 주소를 여기서 찾는다.</summary>
    public string Redis { get; set; } = string.Empty;

    /// <summary>다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름(X02).</summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// FieldServer가 맡고 있는 맵. 이 맵의 NPC는 Field가 메모리에서 직접 소유하므로(G05) NPCServer는 건드리지 않는다.
    /// 여기 없는 맵 — Field가 없는 맵 — 의 순찰과 위치 저장만 이 서버가 맡는다.
    /// </summary>
    public List<int> ActiveMapIds { get; set; } = [];

    public void Validate()
    {
        AcceptedKeys.RequireCallers("NPC:InternalKeys", InternalSecurity.OperatorRole);
        if (WorldId <= 0 || !Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(InternalKey)
            || string.IsNullOrWhiteSpace(Redis) || string.IsNullOrWhiteSpace(AdvertiseHost)
            || ActiveMapIds.Any(id => id <= 0) || ActiveMapIds.Distinct().Count() != ActiveMapIds.Count)
        {
            throw new InvalidOperationException("NPC configuration is invalid.");
        }
    }
}
