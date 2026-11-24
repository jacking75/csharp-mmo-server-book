using System;
using System.Collections.Concurrent;
using System.Threading;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using GatewayServer.Networking;
using GatewayServer.Protocol;

namespace GatewayServer.Redis;

// 패킷 처리 스레드 -> Redis 처리 스레드로 넘기는 토큰 조회 요청.
public sealed record TokenLookupRequest(string SessionId, long AccountId, string EnterFieldToken);

// Redis 처리 스레드 -> 패킷 처리 스레드로 되돌려 주는 조회 결과.
// StoreError가 true이면 Redis 장애로 조회 자체가 실패한 것이다(토큰 없음과 구분).
public sealed record TokenLookupResult(string SessionId, long AccountId, TicketConsumeResult Result)
{
    // Legacy logging only; admission data always comes from the consumed ticket.
    public UserInfo UserInfo => Result.Ticket is null ? null : new UserInfo { NickName = Result.Ticket.NickName };
}

// 전용 스레드 M개에서 Redis 조회를 블로킹으로 처리한다.
// 요청은 패킷 처리 스레드에서 받고, 결과는 내부 패킷으로 패킷 처리 스레드에 되돌려 준다.
// 조회는 요청 간 완전히 독립이고 결과는 세션 샤드로 라우팅되므로 스레드를 늘려도 순서 문제가 없다.
public sealed class RedisProcessor
{
    private readonly BlockingCollection<TokenLookupRequest> _queue = new();
    private readonly RedisTokenStore _tokenStore;
    private readonly PacketDispatcher _dispatcher;
    private readonly GatewayOptions _options;
    private readonly ILogger<RedisProcessor> _logger;
    private readonly GatewayMetrics _metrics;

    private Thread[] _threads;

    public RedisProcessor(
        RedisTokenStore tokenStore,
        PacketDispatcher dispatcher,
        IOptions<GatewayOptions> options,
        ILogger<RedisProcessor> logger,
        GatewayMetrics metrics)
    {
        _tokenStore = tokenStore;
        _dispatcher = dispatcher;
        _options = options.Value;
        _logger = logger;
        _metrics = metrics;
        // 상한이 없는 큐라 거절은 일어나지 않는다. 깊이만 본다 — 로그인 폭주가 여기에 쌓이는지 확인하는 유일한 계기다.
        metrics.ObserveWorkQueue("redis lookup", () => _queue.Count);
    }

    public bool Enqueue(TokenLookupRequest request)
    {
        if (_queue.TryAdd(request))
        {
            return true;
        }

        _metrics.WorkRejected("redis lookup");
        return false;
    }

    public void Start()
    {
        var count = _options.RedisThreadCount;
        if (count <= 0)
        {
            count = 2;
        }

        _threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            _threads[i] = new Thread(Run) { IsBackground = true, Name = $"RedisProcessor-{i}" };
            _threads[i].Start();
        }
    }

    public void Stop()
    {
        _queue.CompleteAdding();
        if (_threads == null)
        {
            return;
        }
        foreach (var thread in _threads)
        {
            thread?.Join();
        }
    }

    private void Run()
    {
        foreach (var request in _queue.GetConsumingEnumerable())
        {
            // 어떤 경우에도 요청 1건당 결과 1건을 회신한다.
            // 회신 누락 = 클라이언트 무응답 + 진행 중 로그인 표식 누수.
            TokenLookupResult result;
            try
            {
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    _tokenStore.Consume(request.AccountId, request.EnterFieldToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis lookup failed. Account={AccountId}", request.AccountId);
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    new TicketConsumeResult(null, string.Empty, true, false));
            }

            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.TokenLookupResult, request.SessionId, result));
        }
    }
}
