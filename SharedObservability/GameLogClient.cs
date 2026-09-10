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

    /// <summary>이 로그를 보내는 서버의 역할(P02). 받는 쪽이 어느 키 꾸러미로 볼지 정하는 값이다.</summary>
    public string CallerRole { get; set; } = string.Empty;

    public int WorldId { get; set; }
}

/// <summary>
/// DB를 직접 만지지 않는 서버(Gateway·Field)가 게임 로그를 DBWorker로 보내는 통로다(O06).
///
/// 게임 루프에서 부르는 <see cref="Enqueue"/>는 메모리 큐에 넣고 끝난다 — HTTP도, 직렬화도, 대기도 없다.
/// 실제 전송은 배경 루프가 1초마다 묶어서 한 번 보낸다. 큐가 가득 차면 버리고 그 수를 남긴다.
/// 유실 정책은 DBWorker 쪽 <c>GameLogWriter</c>와 같다 — 로그를 지키자고 게임을 멈추지 않는다.
/// </summary>
public sealed class GameLogClient(HttpClient client, GameLogOptions options, ILogger<GameLogClient> logger) : BackgroundService
{
    private const int BatchSize = 200;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private long _dropped;

    /// <summary>버린 줄 수. 0이 아니면 적재가 밀리고 있다는 뜻이다.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public void Enqueue(string eventType, long accountId, long characterId, long a = 0, long b = 0, long c = 0, string detail = "")
        => Enqueue(new GameEventRecord
        {
            EventType = eventType,
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            WorldId = options.WorldId,
            AccountId = accountId,
            CharacterId = characterId,
            IntA = a,
            IntB = b,
            IntC = c,
            Detail = detail,
        });

    public void Enqueue(GameEventRecord record)
    {
        if (!_queue.Writer.TryWrite(record)) Interlocked.Increment(ref _dropped);
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(FlushInterval);
        while (!token.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(token); }
            catch (OperationCanceledException) { break; }
            await FlushAsync(token);
        }

        // 종료 직전에 남은 것을 한 번 더 보낸다(O01).
        await FlushAsync(CancellationToken.None);
    }

    private async Task FlushAsync(CancellationToken token)
    {
        while (true)
        {
            var batch = new List<GameEventRecord>(BatchSize);
            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var record)) batch.Add(record);
            if (batch.Count == 0) return;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "internal/logs/append")
                {
                    Content = JsonContent.Create(new GameLogAppendRequest { WorldId = options.WorldId, Events = batch }),
                };
                request.Headers.Add(InternalSecurity.KeyHeader, options.InternalKey);
                request.Headers.Add(InternalSecurity.CallerHeader, options.CallerRole);
                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode) continue;
                Interlocked.Add(ref _dropped, batch.Count);
                logger.LogWarning("Game log append was rejected. Status={Status} Count={Count}", (int)response.StatusCode, batch.Count);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // DBWorker가 잠깐 없어도 게임은 계속 돌아야 한다. 이 배치는 버리고 다음 주기에 계속한다.
                Interlocked.Add(ref _dropped, batch.Count);
                logger.LogWarning(exception, "Game log append failed. Count={Count} Dropped={Dropped}", batch.Count, Dropped);
            }

            return;
        }
    }
}
