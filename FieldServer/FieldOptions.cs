namespace FieldServer;

public sealed class FieldOptions
{
    /// <summary>섹터 한 변의 길이(픽셀). 타일 64픽셀 기준 8칸이다.</summary>
    public const int DefaultSectorSize = 512;

    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
    /// <summary>
    /// 이 채널이 받는 캐릭터 수. 코드에는 상한이 없다 — 머신마다 버티는 인원이 다르므로
    /// 운영하는 쪽이 자기 머신에서 부하를 재서 정한다.
    /// </summary>
    public int MaxCharacters { get; set; }
    public int LeaseSeconds { get; set; }
    public int CleanupIntervalSeconds { get; set; }
    public List<int> ServedMapIds { get; set; } = [];
    public string DbWorkerUrl { get; set; } = string.Empty;
    public string DbWorkerInternalKey { get; set; } = string.Empty;
    /// <summary>캐릭터별 runtime 저장·writer lease 갱신 주기. 첫 저장 시각은 캐릭터마다 흩는다.</summary>
    public int SaveIntervalSeconds { get; set; } = 5;
    /// <summary>
    /// 레인별 동시 소비자 수. 요청은 캐릭터 ID로 소비자를 고르므로 한 캐릭터의 요청은 들어온 순서대로 처리된다.
    /// 세 값의 합(× 이 월드의 Field 수)이 DBWorker 동시 요청 제한(<c>RelationalDatabase:MaxPoolSize</c>,
    /// SQLite는 8)을 넘으면 초과분은 DBWorker가 Overloaded로 거절한다.
    /// </summary>
    public int AdmissionWorkers { get; set; } = 1;
    public int SaveWorkers { get; set; } = 2;
    public int ContentWorkers { get; set; } = 1;

    /// <summary>
    /// 정상 종료에 주는 시한(초). 이 안에 접속자 전원의 마지막 저장과 lease 반납을 마쳐야 한다.
    /// 걸리는 시간은 인원과 <see cref="AdmissionWorkers"/>, DB 왕복 시간에 비례하므로 운영 환경에서 재서 정한다.
    /// </summary>
    public int ShutdownTimeoutSeconds { get; set; } = 30;
    public int GameTcpPort { get; set; } = 25219;

    /// <summary>등록소가 쓰는 Redis 주소. Field 는 게임 상태를 Redis 에 두지 않는다 — 자기 주소를 알리는 데만 쓴다.</summary>
    public string Redis { get; set; } = string.Empty;

    /// <summary>
    /// 다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름.
    /// 링크는 <c>IPAddress.Any</c> 로 듣지만 "어디로 오라"는 말은 따로 해야 한다.
    /// </summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    /// <summary>죽은 뒤 부활 요청을 받아 주기까지 기다리는 시간. 부활은 자동이 아니라 클라이언트가 요청한다.</summary>
    public int ReviveWaitSeconds { get; set; } = 5;

    /// <summary>주인 Gateway가 가져가지 않은 큐 항목을 붙잡아 두는 시간. 이 시간이 지나면 버린다.</summary>
    public int DeferredItemLifetimeMs { get; set; } = 5000;

    // ---- 관심 영역(AOI) --------------------------------------------------------------------

    /// <summary>공간 격자의 섹터 한 변(픽셀).</summary>
    public int SectorSize { get; set; } = DefaultSectorSize;

    /// <summary>내 섹터에서 몇 칸까지를 시야로 볼 것인가. 1이면 3×3 섹터다.</summary>
    public int AoiRadius { get; set; } = 1;

    /// <summary>이 거리(픽셀) 안의 엔티티는 매 주기, 밖은 <see cref="FarUpdateIntervalCycles"/>주기마다 보낸다.</summary>
    public float NearRadius { get; set; } = 640f;

    /// <summary>시야 갱신 주기를 게임 틱 수로 센다. 2틱 = 100ms다.</summary>
    public int AoiIntervalTicks { get; set; } = 2;

    /// <summary>먼 엔티티는 이만큼의 시야 주기마다 한 번만 보낸다. 5주기 = 500ms.</summary>
    public int FarUpdateIntervalCycles { get; set; } = 5;

    /// <summary>
    /// 한 세션이 동시에 보는 다른 캐릭터 수의 상한. 넘으면 가까운 순으로 자른다. 0이면 자르지 않는다.
    /// 한곳에 사람이 몰리면 세션당 대역폭이 시야 안 인원에 비례해 늘어나므로, 운영 환경의 회선과 클라이언트 사양으로 정한다.
    /// </summary>
    public int MaxVisiblePlayers { get; set; }

    /// <summary>한 세션이 아직 가져가지 못한 AOI 패킷이 이보다 많으면 이번 주기를 건너뛴다(느린 클라이언트 대응).</summary>
    public int MaxPendingAoiPacketsPerSession { get; set; } = 24;

    public void Validate()
    {
        if (WorldId <= 0 || ChannelId <= 0 || MapId <= 0 || MaxCharacters < 1
            || LeaseSeconds <= 0 || CleanupIntervalSeconds <= 0
            || !float.IsFinite(SpawnX) || !float.IsFinite(SpawnY) || SaveIntervalSeconds is < 1 or > 30
            || AdmissionWorkers < 1 || SaveWorkers < 1 || ContentWorkers < 1 || ShutdownTimeoutSeconds < 1
            || DeferredItemLifetimeMs is < 1 or > 60_000 || ReviveWaitSeconds is < 0 or > 300
            || GameTcpPort is < 1 or > 65535 || ServedMapIds.Count == 0 || !ServedMapIds.Contains(MapId)
            || string.IsNullOrWhiteSpace(Redis) || string.IsNullOrWhiteSpace(AdvertiseHost)
            || ServedMapIds.Any(id => id <= 0) || ServedMapIds.Distinct().Count() != ServedMapIds.Count
            || SectorSize is < 64 or > 8192 || AoiRadius is < 0 or > 8
            || !float.IsFinite(NearRadius) || NearRadius < 0f
            || AoiIntervalTicks is < 1 or > 20 || FarUpdateIntervalCycles is < 1 or > 100
            || MaxPendingAoiPacketsPerSession is < 3 or > 1000 || MaxVisiblePlayers < 0
            || !Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(DbWorkerInternalKey))
        {
            throw new InvalidOperationException("Field configuration is invalid.");
        }
    }
}
