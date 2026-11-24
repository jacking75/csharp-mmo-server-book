using FieldServer;
using FieldServer.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>저장 폭주가 입장·퇴장을 같은 줄에 세우지 않는지, 같은 캐릭터의 요청이 순서를 지키는지 확인한다.</summary>
public class DbOperationProcessorTests
{
    [Fact]
    public async Task 저장_레인이_가득_차도_입장_레인은_즉시_처리한다()
    {
        var (processor, logic, handler) = Create();
        await processor.StartAsync(CancellationToken.None);

        try
        {
            var savesDone = 0;
            for (var characterId = 1; characterId <= 258; characterId++)
            {
                processor.Save(Save(characterId), DbLane.Save, _ => savesDone++);
            }

            await handler.SaveStarted.Task;

            var admitted = false;
            processor.Acquire(FieldFixtures.Admission(), "field:new", _ => admitted = true);
            Assert.True(await PumpUntilAsync(logic, () => admitted, TimeSpan.FromSeconds(1)));

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            Assert.True(await PumpUntilAsync(logic, () => savesDone == 258, TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task 저장_레인은_설정한_스레드_수까지_동시에_요청한다()
    {
        var (processor, logic, handler) = Create();
        await processor.StartAsync(CancellationToken.None);

        try
        {
            var saveWorkers = Options().SaveWorkers;
            var savesDone = 0;
            for (var characterId = 1; characterId <= saveWorkers; characterId++)
            {
                processor.Save(Save(characterId), DbLane.Save, _ => savesDone++);
            }

            await handler.SaveStarted.Task;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (handler.MaxConcurrentSaves < saveWorkers && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            Assert.Equal(saveWorkers, handler.MaxConcurrentSaves);

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            Assert.True(await PumpUntilAsync(logic, () => savesDone == saveWorkers, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task 같은_캐릭터의_요청은_스레드가_여럿이어도_차례로_처리한다()
    {
        var (processor, logic, handler) = Create();
        await processor.StartAsync(CancellationToken.None);

        try
        {
            // 스레드는 둘이지만 같은 캐릭터라 같은 줄에 선다. 앞 요청이 끝나기 전에 뒤 요청이 시작되면 순서가 깨진 것이다.
            var savesDone = 0;
            processor.Save(Save(7), DbLane.Save, _ => savesDone++);
            processor.Save(Save(7), DbLane.Save, _ => savesDone++);
            await handler.SaveStarted.Task;
            await Task.Delay(200);
            Assert.Equal(1, handler.MaxConcurrentSaves);

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            Assert.True(await PumpUntilAsync(logic, () => savesDone == 2, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
        }
    }

    private static (DbOperationProcessor Processor, LogicQueue Logic, FakeDbWorkerHandler Handler) Create()
    {
        var options = Options();
        var handler = new FakeDbWorkerHandler { HoldSaves = true };
        var logic = new LogicQueue();
        var client = new DbWorkerClient(new HttpClient(handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options);

        return (new DbOperationProcessor(client, logic, options, NullLogger<DbOperationProcessor>.Instance), logic, handler);
    }

    /// <summary>DB 스레드가 돌려준 결과는 로직 큐에 들어온다. 로직 스레드 대신 테스트가 큐를 비우며 조건을 기다린다.</summary>
    private static async Task<bool> PumpUntilAsync(LogicQueue logic, Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            while (logic.TryTake(out var work))
            {
                work();
            }

            if (condition())
            {
                return true;
            }

            await Task.Delay(1);
        }

        return false;
    }

    private static FieldOptions Options() => new()
    {
        WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1,
        DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key", SaveWorkers = 2,
    };

    private static PlayerSave Save(long characterId)
        => new(1, characterId, "field:test", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N"));
}
