using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using SharedProtocol;

/// <summary>
/// 봇 한 개의 수명이다. 계정 생성 → 로그인 → 캐릭터 생성 → 입장 → 랜덤 워크 + 주기적 스킬 → 퇴장.
/// 실제 클라이언트와 같은 순서로 HTTP와 TCP를 쓰고, 측정값은 공개 속성으로 남긴다.
/// </summary>
sealed partial class LoadBot(int index, string tag, HttpClient http, string gatewayHost, int gatewayPort, int worldId,
    long measureFrom, long deadline, float spread, float wanderRadius, string gatewayThumbprint, int channelId)
{
    // 서버는 초당 30회를 넘는 이동 입력을 3회까지만 봐준 뒤 이동을 막는다(PlayerState.SetInput).
    // 최소 주기 50ms는 초당 20회라 그 한도 아래다.
    private const int MoveIntervalMinMs = 50;
    private const int MoveIntervalMaxMs = 100;
    private const int TurnIntervalMs = 500;
    private const int SkillRetryMs = 1000;

    // 봇이 포털을 밟아 다른 맵으로 넘어가면 "맵 1에 N명"이라는 측정 조건이 흐트러진다.
    // 포털 위치는 서버와 같은 맵 자료(MapCatalog)에서 읽는다. 하드코딩하면 맵에 포털이 늘 때 조용히 어긋난다.
    // 흩어질 자리는 포털에서 이만큼 떨어진 곳으로 고르고, 걷다가 이 거리 안으로 다가가면 방향을 돌린다.
    private const float PortalKeepOut = 200f;
    private const float PortalLookAhead = 100f;

    // 맵 1(6400×4096)의 안쪽. 바깥 두 타일은 넘어갈 수 없는 산맥이라 그보다 넉넉히 잡는다.
    private const float MapMinX = 320f;
    private const float MapMaxX = 6080f;
    private const float MapMinY = 320f;
    private const float MapMaxY = 3776f;

    private readonly ConcurrentQueue<(uint Sequence, long SentAt)> _pendingMoves = new();
    private readonly Dictionary<int, long> _skillReadyAt = [];
    private TcpClient? _client;
    private NetworkStream? _stream;
    // 클라이언트 구간 암호화. 지문을 주지 않으면 null 이고 예전처럼 평문으로 붙는다.
    private ClientLinkCipher? _cipher;
    private long _characterId;
    private long _enteredAt;
    private long _droppedAt;
    private long _lastSnapshotAt;
    private float _spawnX;
    private float _spawnY;
    // 이 봇이 맴돌 자리. spread가 0이면 스폰과 같다(기준선 재현용).
    private float _homeX;
    private float _homeY;
    private uint _sequence;
    private bool _leaving;
    // 죽으면 서버가 이동·스킬을 모두 막는다. 봇이 시체로 남아 표본을 왜곡하지 않게 부활할 수 있는 시각을 들고 있는다.
    private long _reviveAt;
    private volatile bool _dead;
    private volatile SkillData[] _skills = [];
    private volatile Vision _vision = new(0f, 0f);
    // 서버가 보내 준 시야. 수신 루프만 고치고, 보내는 쪽은 _vision 스냅샷으로 읽는다.
    private readonly Dictionary<long, (float X, float Y)> _visibleNpcs = [];
    private readonly HashSet<long> _visiblePlayers = [];

    public int Index => index;
    public bool Entered { get; private set; }
    public string? Failure { get; private set; }
    public int Disconnects { get; private set; }
    public int MapId { get; private set; }

    /// <summary>이 봇이 들어간 채널. 서버가 실제로 배정한 값이라 분산이 됐는지 이 값으로 본다.</summary>
    public int ChannelId { get; private set; }
    public long MovesSent { get; private set; }
    public long SkillsUsed { get; private set; }
    public long Deaths { get; private set; }
    public long ReceivedBytes { get; private set; }
    public long SnapshotCount { get; private set; }
    public long SnapshotBytes { get; private set; }
    public List<double> MoveRttMs { get; } = [];
    public List<double> SnapshotIntervalMs { get; } = [];

    /// <summary>시야에 들어와 있던 다른 캐릭터 수의 표본. AOI가 실제로 좁히고 있는지를 이 값으로 본다.</summary>
    public List<double> VisiblePlayerSamples { get; } = [];
    public List<double> VisibleNpcSamples { get; } = [];

    /// <summary>이 봇이 측정 구간에 실제로 접속해 있던 시간(초). 도중에 끊겼으면 끊긴 시각까지만 센다.</summary>
    public double MeasuredSeconds => Entered
        ? Math.Max(0d, ElapsedMs(Math.Max(_enteredAt, measureFrom), _droppedAt == 0 ? deadline : Math.Min(deadline, _droppedAt)) / 1000d)
        : 0d;

    public async Task RunAsync()
    {
        try
        {
            await EnterAsync();
        }
        catch (Exception exception)
        {
            Failure = exception.Message;
            Dispose();
            return;
        }

        using var session = new CancellationTokenSource();
        var receive = ReceiveAsync(session.Token);
        try
        {
            await SendAsync(new SkillListRequest(), PacketId.SkillListRequest, session.Token);
            await PlayAsync(session.Token);
            _leaving = true;
            await SendAsync(new LeaveFieldRequest(), PacketId.LeaveFieldRequest, session.Token);
        }
        catch (Exception exception)
        {
            // 여기서 _leaving을 세우지 않는다. 정상 퇴장이 아니었다는 사실을 수신 루프가 끊김으로 세어야 한다.
            Failure ??= exception.Message;
        }

        // 퇴장 응답을 받으면 수신 루프가 스스로 끝난다. 응답이 없으면 5초 뒤 접는다.
        session.CancelAfter(TimeSpan.FromSeconds(5));
        await receive;
        Dispose();
    }

    private void Dispose()
    {
        _cipher?.Dispose();
        _cipher = null;
        _stream?.Dispose();
        _client?.Dispose();
    }

    private static double ElapsedMs(long from, long to) => (to - from) * 1000d / Stopwatch.Frequency;
    private static long Ticks(int milliseconds) => milliseconds * Stopwatch.Frequency / 1000;

    /// <summary>수신 루프가 보내는 쪽에 알려 주는 최신 시야. 통째로 바꿔 끼워 찢어진 값을 읽지 않는다.</summary>
    private sealed record Vision(float X, float Y, KeyValuePair<long, (float X, float Y)>[] Npcs)
    {
        public Vision(float x, float y) : this(x, y, [])
        {
        }
    }
}
