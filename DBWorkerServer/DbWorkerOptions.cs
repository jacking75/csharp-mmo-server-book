namespace DBWorkerServer;

public sealed class DbWorkerOptions
{
    public int WorldId { get; set; }
    public string InternalKey { get; set; } = string.Empty;
    public int WriterLeaseSeconds { get; set; } = 20;

    /// <summary>인벤토리에 들어갈 수 있는 아이템 칸 수. 가득 차면 드롭이 버려진다(G05).</summary>
    public int InventoryCapacity { get; set; } = 64;

    /// <summary>랭킹(C06)이 쓰는 Redis 주소. 다른 서버와 같은 인스턴스를 본다. 등록소(X02)도 같은 Redis 를 쓴다.</summary>
    public string Redis { get; set; } = string.Empty;

    /// <summary>다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름(X02).</summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    public void Validate()
    {
        if (WorldId <= 0 || string.IsNullOrWhiteSpace(InternalKey) || WriterLeaseSeconds is < 5 or > 120
            || InventoryCapacity is < 1 or > 1000 || string.IsNullOrWhiteSpace(Redis) || string.IsNullOrWhiteSpace(AdvertiseHost))
            throw new InvalidOperationException("DBWorker configuration is invalid.");
    }
}
