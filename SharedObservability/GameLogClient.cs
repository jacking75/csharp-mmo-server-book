using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using System.Threading.Channels;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using SharedProtocol;

namespace SharedObservability;

public sealed class GameLogOptions
{
    public string DbWorkerUrl { get; set; } = string.Empty;
    public string InternalKey { get; set; } = string.Empty;

    /// <summary>이 로그를 보내는 서버의 역할. 받는 쪽이 어느 키 꾸러미로 볼지 정하는 값이다.</summary>
    public string CallerRole { get; set; } = string.Empty;

    public int WorldId { get; set; }
}

/// <summary>
/// DB를 직접 만지지 않는 서버(Gateway·Field)가 게임 로그를 DBWorker로 보내는 통로다.
///
/// 게임 루프에서 부르는 <see cref="Enqueue"/>는 메모리 큐에 넣고 끝난다 — HTTP도, 직렬화도, 대기도 없다.
/// 실제 전송은 배경 루프가 1초마다 묶어서 한 번 보낸다. 큐가 가득 차면 버리고 그 수를 남긴다.
/// 유실 정책은 DBWorker 쪽 <c>GameLogWriter</c>와 같다 — 로그를 지키자고 게임을 멈추지 않는다.
/// </summary>
public sealed class GameLogClient : BackgroundService
{
    /// <summary>이 클라이언트의 지표 이름. <c>AddGameServerMetrics</c>가 모든 서버에 등록한다.</summary>
    public const string MeterName = "MMORPG.GameLogClient";

    private const int BatchSize = 200;

    /// <summary>한 배치를 보내다 일시적으로 실패했을 때 다시 시도하는 최대 횟수(주기마다 한 번씩). 넘으면 버리고 센다.</summary>
    private const int MaxSendAttempts = 3;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        // DropWrite는 가득 차도 TryWrite가 true를 돌려주며 조용히 버린다. Wait여야 false가 나와 버린 수를 셀 수 있다.
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private readonly HttpClient _client;
    private readonly GameLogOptions _options;
    private readonly ILogger<GameLogClient> _logger;
    private readonly List<GameEventRecord> _pending = new(BatchSize);
    private int _failedAttempts;
    private long _dropped;

    public GameLogClient(HttpClient client, GameLogOptions options, ILogger<GameLogClient> logger)
    {
        _client = client;
        _options = options;
        _logger = logger;

        // 버린 수는 /metrics로 나간다. 예전에는 읽을 길이 없는 프로퍼티뿐이라 운영이 볼 수 없었다.
        var meter = new Meter(MeterName);
        meter.CreateObservableCounter("gamelog.client.dropped", () => Dropped, "{event}",
            "큐가 가득 차거나 전송이 끝내 실패해 버린 게임 로그 줄 수. 0이 아니면 DBWorker 적재가 밀리거나 닿지 않는다.");
        meter.CreateObservableGauge("gamelog.client.queue.depth", () => _queue.Reader.Count, "{event}",
            "DBWorker로 보내기를 기다리는 게임 로그 줄 수.");
    }

    /// <summary>버린 줄 수. 0이 아니면 적재가 밀리고 있다는 뜻이다.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public void Enqueue(string eventType, long accountId, long characterId,
        long a = 0, long b = 0, long c = 0, string detail = "")
        => Enqueue(new GameEventRecord
        {
            EventType = eventType,
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            WorldId = _options.WorldId,
            AccountId = accountId,
            CharacterId = characterId,
            IntA = a,
            IntB = b,
            IntC = c,
            Detail = detail,
        });

    public void Enqueue(GameEventRecord record)
    {
        if (!_queue.Writer.TryWrite(record))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(FlushInterval);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await FlushAsync(token);
        }

        // 종료 직전에 남은 것을 한 번 더 보낸다.
        await FlushAsync(CancellationToken.None);

        if (_pending.Count > 0)
        {
            // 종료 중에는 더 재시도할 기회가 없다. 잃는 줄 수를 남긴다.
            Interlocked.Add(ref _dropped, _pending.Count);
            _logger.LogError("Game log lines lost at shutdown. Count={Count}", _pending.Count);
        }
    }

    /// <summary>
    /// 보내다 실패한 배치(<see cref="_pending"/>)는 비우지 않고 다음 주기에 다시 보낸다. 최대 <see cref="MaxSendAttempts"/>번이다.
    /// 응답만 유실된 경우 같은 줄이 두 번 적재될 수 있다(최소 한 번 전달). 거절(4xx)은 다시 보내도 같으므로 바로 버린다.
    /// </summary>
    private async Task FlushAsync(CancellationToken token)
    {
        while (true)
        {
            while (_pending.Count < BatchSize && _queue.Reader.TryRead(out var record))
            {
                _pending.Add(record);
            }

            if (_pending.Count == 0)
            {
                return;
            }

            // 전송 한 번을 한 사건으로 묶는다. 이 로그와 DBWorker의 수신 로그가 같은 상관 ID를 갖는다.
            using var activity = BackgroundActivity.Start("game log append");

            var (sent, retriable) = await SendPendingAsync(token);
            if (sent)
            {
                _pending.Clear();
                _failedAttempts = 0;
                continue;
            }

            if (retriable && ++_failedAttempts < MaxSendAttempts)
            {
                return;
            }

            Interlocked.Add(ref _dropped, _pending.Count);
            _logger.LogError("Game log batch dropped. Count={Count} Dropped={Dropped}", _pending.Count, Dropped);
            _pending.Clear();
            _failedAttempts = 0;
            return;
        }
    }

    /// <summary>쌓인 배치를 DBWorker로 한 번 보낸다. 실패했다면 다시 보낼 만한 실패인지도 함께 돌려준다.</summary>
    private async Task<(bool Sent, bool Retriable)> SendPendingAsync(CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "internal/logs/append")
            {
                Content = JsonContent.Create(new GameLogAppendRequest { WorldId = _options.WorldId, Events = _pending }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.InternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, _options.CallerRole);

            using var response = await _client.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                return (true, false);
            }

            _logger.LogWarning("Game log append was rejected. Status={Status} Count={Count} Attempt={Attempt}",
                (int)response.StatusCode, _pending.Count, _failedAttempts + 1);
            return (false, (int)response.StatusCode >= 500);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // DBWorker가 잠깐 없어도 게임은 계속 돌아야 한다. 스택은 남기지 않는다(주기마다 같은 줄이 반복된다).
            _logger.LogWarning("Game log append failed. Count={Count} Attempt={Attempt} Error={Error}",
                _pending.Count, _failedAttempts + 1, exception.GetType().Name);
            return (false, true);
        }
    }
}
