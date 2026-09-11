using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Threading.Channels;

using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// 게임 로그를 Log DB에 비동기 배치로 적재한다(O06).
///
/// 게임 루프와 게임 트랜잭션은 이 적재를 절대 기다리지 않는다. 그래서 <see cref="Enqueue"/>는 절대 막히지 않고,
/// 큐가 가득 차면 <b>버린다</b>. 이것이 이 파이프라인의 유실 정책이고, 의식적인 선택이다 —
/// 로그 한 줄을 지키자고 전투를 멈추는 것이 더 나쁘다. 버린 수는 지표로 드러내므로 조용히 사라지지는 않는다.
///
/// 정산처럼 한 줄도 잃으면 안 되는 것은 이 길로 보내지 않는다. 그런 값은 Game DB 트랜잭션 안에 남긴다.
/// </summary>
public sealed class GameLogWriter : BackgroundService
{
    /// <summary>한 번의 INSERT에 담는 최대 줄 수. 파라미터 수(9칸 × 줄 수)가 드라이버 상한에 닿지 않는 크기다.</summary>
    private const int BatchSize = 200;

    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private static readonly string[] SqlIdentifiers =
    [
        "OccurredAtUnixMs", "CharacterId", "EventType", "AccountId", "GameEvent", "WorldId", "Detail", "IntA", "IntB", "IntC"
    ];

    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(8192) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private readonly IRelationalConnectionFactory _connections;
    private readonly IDatabaseDialect _dialect;
    private readonly ILogger<GameLogWriter> _logger;
    private readonly Counter<long> _accepted;
    private readonly Counter<long> _dropped;

    public GameLogWriter(IRelationalConnectionFactory connections, IDatabaseDialect dialect, ILogger<GameLogWriter> logger)
    {
        _connections = connections;
        _dialect = dialect;
        _logger = logger;
        var meter = new Meter(DbWorkerMetrics.MeterName);
        _accepted = meter.CreateCounter<long>("gamelog.events.accepted", "{event}", "적재 큐에 들어간 게임 로그 줄 수.");
        _dropped = meter.CreateCounter<long>("gamelog.events.dropped", "{event}", "큐가 가득 차 버린 게임 로그 줄 수. 0이 아니면 적재가 밀리고 있다.");
    }

    /// <summary>큐에 넣고 바로 돌아온다. 가득 차 있으면 버리고 false다.</summary>
    public bool Enqueue(GameEventRecord record)
    {
        if (_queue.Writer.TryWrite(record)) { _accepted.Add(1); return true; }
        _dropped.Add(1);
        return false;
    }

    public int Enqueue(IEnumerable<GameEventRecord> records) => records.Count(Enqueue);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var batch = new List<GameEventRecord>(BatchSize);
        using var timer = new PeriodicTimer(FlushInterval);
        while (!token.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(token); }
            catch (OperationCanceledException) { break; }
            try { await DrainAsync(batch, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogError(exception, "Game log drain iteration failed."); }
        }

        // 종료 직전에 남은 것을 한 번 더 비운다(O01). 취소된 토큰으로는 쓸 수 없으므로 새 토큰을 쓴다.
        try { await DrainAsync(batch, CancellationToken.None); }
        catch (Exception exception) { _logger.LogError(exception, "Final game log drain failed."); }
    }

    private async Task DrainAsync(List<GameEventRecord> batch, CancellationToken token)
    {
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var record)) batch.Add(record);
            if (batch.Count == 0) return;
            try { await InsertAsync(batch, token); }
            catch (Exception exception)
            {
                // 적재 실패는 서비스를 멈출 이유가 아니다. 다만 조용히 넘기면 BI가 비어 있는 것을 아무도 모른다.
                _logger.LogError(exception, "Game log batch insert failed. Count={Count}", batch.Count);
                _dropped.Add(batch.Count);
                return;
            }
        }
    }

    private async Task InsertAsync(IReadOnlyList<GameEventRecord> batch, CancellationToken token)
    {
        await using var connection = await _connections.OpenAsync("Log", token);
        await using var command = connection.CreateCommand();
        var values = new List<string>(batch.Count);
        for (var index = 0; index < batch.Count; index++)
        {
            values.Add($"(@t{index},@o{index},@w{index},@a{index},@c{index},@x{index},@y{index},@z{index},@d{index})");
            Add(command, $"@t{index}", batch[index].EventType);
            Add(command, $"@o{index}", batch[index].OccurredAtUnixMs);
            Add(command, $"@w{index}", batch[index].WorldId);
            Add(command, $"@a{index}", batch[index].AccountId);
            Add(command, $"@c{index}", batch[index].CharacterId);
            Add(command, $"@x{index}", batch[index].IntA);
            Add(command, $"@y{index}", batch[index].IntB);
            Add(command, $"@z{index}", batch[index].IntC);
            Add(command, $"@d{index}", batch[index].Detail);
        }

        command.CommandText = SqlIdentifierQuoter.Quote(
            "INSERT INTO GameEvent (EventType,OccurredAtUnixMs,WorldId,AccountId,CharacterId,IntA,IntB,IntC,Detail) VALUES "
            + string.Join(",", values), _dialect, SqlIdentifiers);
        await command.ExecuteNonQueryAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
