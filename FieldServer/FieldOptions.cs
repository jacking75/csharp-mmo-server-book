namespace FieldServer;

public sealed class FieldOptions
{
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
    public int MaxCharacters { get; set; }
    public int LeaseSeconds { get; set; }
    public int CleanupIntervalSeconds { get; set; }
    public List<int> ServedMapIds { get; set; } = [];
    public string DbWorkerUrl { get; set; } = string.Empty;
    public string DbWorkerInternalKey { get; set; } = string.Empty;
    public int SaveIntervalSeconds { get; set; } = 5;
    public int GameTcpPort { get; set; } = 25219;

    /// <summary>죽은 뒤 부활 요청을 받아 주기까지 기다리는 시간. 부활은 자동이 아니라 클라이언트가 요청한다(G03).</summary>
    public int ReviveWaitSeconds { get; set; } = 5;

    /// <summary>주인 Gateway가 가져가지 않은 큐 항목을 붙잡아 두는 시간. 이 시간이 지나면 버린다.</summary>
    public int DeferredItemLifetimeMs { get; set; } = 5000;

    public void Validate()
    {
        if (WorldId <= 0 || ChannelId <= 0 || MapId <= 0 || MaxCharacters is < 1 or > 32
            || LeaseSeconds <= 0 || CleanupIntervalSeconds <= 0
            || !float.IsFinite(SpawnX) || !float.IsFinite(SpawnY) || SaveIntervalSeconds is < 1 or > 30
            || DeferredItemLifetimeMs is < 1 or > 60_000 || ReviveWaitSeconds is < 0 or > 300
            || GameTcpPort is < 1 or > 65535 || ServedMapIds.Count == 0 || !ServedMapIds.Contains(MapId)
            || ServedMapIds.Any(id => id <= 0) || ServedMapIds.Distinct().Count() != ServedMapIds.Count
            || !Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(DbWorkerInternalKey))
        {
            throw new InvalidOperationException("Field configuration is invalid.");
        }
    }
}
