using System;
using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using SharedProtocol;

namespace GatewayServer.Networking;

/// <summary>
/// 세션마다 패킷 종류별 토큰 버킷을 두고 유입을 제한한다.
///
/// 예전에는 이동 입력에만 제한이 있었고, 그것도 Field 안쪽(PlayerState.SetInput)이었다.
/// 그래서 공격·스킬·인벤토리 요청은 무제한으로 들어와 Field 게임 루프와 DB까지 그대로 흘러갔다.
/// 여기서 막으면 그 비용이 애초에 발생하지 않는다.
///
/// 종류를 넷으로만 나눈다(이동·행동·조회·채팅). 이동은 초당 수십 번이 정상이고, 전투 행동은 그보다 훨씬 드물며,
/// 목록 조회는 화면을 열 때만 필요하고, 채팅은 도배를 따로 막아야 한다. 더 잘게 나누면 표만 늘고 판단은 나아지지 않는다.
///
/// 버킷 하나를 만지는 것은 항상 그 세션의 샤드 스레드다(PacketDispatcher가 세션 ID로 샤딩한다).
/// 세션 등록·해제만 다른 스레드에서 오므로 바깥 사전만 동시 자료구조로 둔다.
/// </summary>
public sealed class SessionRateLimiter
{
    private readonly ConcurrentDictionary<string, Buckets> _sessions = new();
    private readonly GatewayOptions _options;
    private readonly TimeProvider _time;
    private readonly GatewayMetrics _metrics;
    private readonly ILogger<SessionRateLimiter> _logger;

    public SessionRateLimiter(IOptions<GatewayOptions> options, TimeProvider time, GatewayMetrics metrics,
        ILogger<SessionRateLimiter> logger)
    {
        _options = options.Value;
        _time = time;
        _metrics = metrics;
        _logger = logger;
    }

    /// <summary>제한에 걸리면 false다. 걸린 패킷은 버린다.</summary>
    public bool Allow(string sessionId, ushort packetId)
    {
        var kind = KindOf(packetId);
        var buckets = _sessions.GetOrAdd(sessionId, _ => new Buckets(_options, _time));
        if (buckets.Take(kind, _time.GetTimestamp()))
        {
            return true;
        }

        _metrics.RateLimited(kind.ToString());

        // 한 번 넘친 것은 조용히 버리고, 짧은 시간 안에 계속 넘치는 세션만 끊는다.
        // 화면 전환처럼 순간적으로 몰리는 정상 동작까지 끊으면 그것대로 장애다.
        if (buckets.Violations < _options.RateLimitViolationsBeforeClose)
        {
            return false;
        }

        _logger.LogWarning("Session {SessionId} closed: inbound rate limit exceeded. Kind={Kind}", sessionId, kind);
        buckets.RequestClose = true;
        return false;
    }

    /// <summary>이 세션을 끊어야 하는가. <see cref="Allow"/>가 계속 거절한 뒤에만 true가 된다.</summary>
    public bool ShouldClose(string sessionId) => _sessions.TryGetValue(sessionId, out var buckets) && buckets.RequestClose;

    public void Forget(string sessionId) => _sessions.TryRemove(sessionId, out _);

    private static RateKind KindOf(ushort packetId) => (PacketId)packetId switch
    {
        PacketId.MoveInput => RateKind.Move,
        PacketId.AttackNpcRequest or PacketId.UseSkillRequest or PacketId.ReviveRequest
            or PacketId.ChangeEquipmentRequest or PacketId.DiscardItemRequest
            // 6단계 콘텐츠 명령도 행동이다. 목록 조회 버킷에 같이 두면 창을 몇 개 여는 것만으로
            // 파티 수락이나 거래 확정이 조용히 사라진다.
            or PacketId.PartyCommandRequest or PacketId.SocialCommandRequest or PacketId.ShopCommandRequest
            or PacketId.MailClaimRequest or PacketId.QuestCommandRequest or PacketId.TradeCommandRequest
            // 채널 변경은 전이 절차를 통째로 돌린다. 연타로 그것을 돌리게 두면 안 된다.
            or PacketId.ChannelChangeRequest => RateKind.Action,
        // 채팅은 사람이 치는 속도가 상한이다. 조회와 섞으면 둘 중 하나가 반드시 잘못된 한도를 갖는다.
        PacketId.ChatRequest => RateKind.Chat,
        _ => RateKind.Query,
    };

    private enum RateKind { Move, Action, Query, Chat }

    private sealed class Buckets
    {
        private readonly Bucket _move;
        private readonly Bucket _action;
        private readonly Bucket _query;
        private readonly Bucket _chat;
        private readonly TimeProvider _time;
        private readonly TimeSpan _violationWindow;
        private long _windowStartedAt;

        public Buckets(GatewayOptions options, TimeProvider time)
        {
            var now = time.GetTimestamp();
            var frequency = time.TimestampFrequency;
            _time = time;
            _violationWindow = TimeSpan.FromSeconds(options.RateLimitViolationWindowSeconds);
            _windowStartedAt = now;
            _move = new Bucket(options.MoveInputRatePerSecond, now, frequency);
            _action = new Bucket(options.ActionRatePerSecond, now, frequency);
            _query = new Bucket(options.QueryRatePerSecond, now, frequency);
            _chat = new Bucket(options.ChatRatePerSecond, now, frequency);
        }

        public int Violations { get; private set; }
        public bool RequestClose { get; set; }

        public bool Take(RateKind kind, long timestamp)
        {
            var bucket = kind switch { RateKind.Move => _move, RateKind.Action => _action, RateKind.Chat => _chat, _ => _query };
            if (bucket.Take(timestamp))
            {
                return true;
            }

            if (_time.GetElapsedTime(_windowStartedAt, timestamp) >= _violationWindow)
            {
                _windowStartedAt = timestamp;
                Violations = 0;
            }

            Violations++;
            return false;
        }
    }

    // 1초에 rate개를 채우고 최대 rate개까지 모아 두는 버킷. 잠깐 몰리는 것은 통과시키고 꾸준한 과부하만 막는다.
    private sealed class Bucket(int ratePerSecond, long startedAt, long timestampFrequency)
    {
        private readonly double _rate = Math.Max(1, ratePerSecond);
        private double _tokens = Math.Max(1, ratePerSecond);
        private long _lastRefill = startedAt;

        public bool Take(long timestamp)
        {
            var elapsed = (timestamp - _lastRefill) / (double)timestampFrequency;
            if (elapsed > 0)
            {
                _lastRefill = timestamp;
                _tokens = Math.Min(_rate, _tokens + elapsed * _rate);
            }

            if (_tokens < 1d)
            {
                return false;
            }

            _tokens -= 1d;
            return true;
        }
    }
}
