using DBWorkerServer;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 게임 로그 큐가 가득 찬 뒤의 센 값. 큐 모드가 DropWrite면 TryWrite가 true를 돌려주며 조용히 버려서
/// 20,000줄 중 절반만 적재됐는데도 accepted만 오르고 dropped는 시계열조차 없었다.
/// </summary>
public class GameLogQueueTests
{
    [Fact]
    public void WriterReportsRejectedLinesWhenQueueIsFull()
    {
        // 소비자(배경 루프)를 시작하지 않으므로 큐는 한 줄도 비워지지 않는다. DB는 쓰지 않아 연결 객체는 필요 없다.
        var writer = new GameLogWriter(null!, null!, NullLogger<GameLogWriter>.Instance);
        var records = Enumerable.Range(0, 8192 + 10).Select(_ => new GameEventRecord { EventType = GameEventType.Login });

        var accepted = writer.Enqueue(records);

        Assert.Equal(8192, accepted);
    }

    [Fact]
    public void ClientCountsLinesItCouldNotQueue()
    {
        var client = new GameLogClient(new HttpClient(), new GameLogOptions(), NullLogger<GameLogClient>.Instance);

        for (var i = 0; i < 4096 + 10; i++)
        {
            client.Enqueue(GameEventType.Login, 1, 1);
        }

        Assert.Equal(10, client.Dropped);
    }

    [Fact]
    public void WriterClampsValuesThatWouldBreakTheWholeBatchInsert()
    {
        var writer = new GameLogWriter(null!, null!, NullLogger<GameLogWriter>.Instance);
        var record = new GameEventRecord { EventType = new string('t', 100), Detail = new string('d', 1000) };

        writer.Enqueue(record);

        Assert.Equal(32, record.EventType.Length);
        Assert.Equal(256, record.Detail.Length);
    }
}
