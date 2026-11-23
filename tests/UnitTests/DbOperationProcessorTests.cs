using FieldServer;
using FieldServer.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>저장 폭주가 입장·퇴장을 같은 줄에 세우지 않는지 확인한다.</summary>
public class DbOperationProcessorTests
{
    [Fact]
    public async Task 저장_레인이_가득_차도_입장_레인은_즉시_처리한다()
    {
        var options = Options();
        var handler = new FakeDbWorkerHandler { HoldSaves = true };
        var processor = new DbOperationProcessor(new DbWorkerClient(new HttpClient(handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options), options, NullLogger<DbOperationProcessor>.Instance);
        await processor.StartAsync(CancellationToken.None);
        try
        {
            var saves = Enumerable.Range(1, 258)
                .Select(characterId => processor.SaveAsync(Save(characterId), DbLane.Save, CancellationToken.None))
                .ToArray();
            await handler.SaveStarted.Task;

            var admission = processor.AcquireAsync(FieldFixtures.Admission(), "field:new", CancellationToken.None);
            var completed = await Task.WhenAny(admission, Task.Delay(TimeSpan.FromSeconds(1)));
            Assert.Same(admission, completed);

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            await Task.WhenAll(saves);
        }
        finally { await processor.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task 저장_레인은_설정한_워커_수까지_동시에_요청한다()
    {
        var options = Options();
        var handler = new FakeDbWorkerHandler { HoldSaves = true };
        var processor = new DbOperationProcessor(new DbWorkerClient(new HttpClient(handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options), options, NullLogger<DbOperationProcessor>.Instance);
        await processor.StartAsync(CancellationToken.None);
        try
        {
            var saves = Enumerable.Range(1, options.SaveWorkers)
                .Select(characterId => processor.SaveAsync(Save(characterId), DbLane.Save, CancellationToken.None))
                .ToArray();
            await handler.SaveStarted.Task;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (handler.MaxConcurrentSaves < options.SaveWorkers && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(10);
            Assert.Equal(options.SaveWorkers, handler.MaxConcurrentSaves);

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            await Task.WhenAll(saves);
        }
        finally { await processor.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task 같은_캐릭터의_요청은_소비자가_여럿이어도_차례로_처리한다()
    {
        var options = Options();
        var handler = new FakeDbWorkerHandler { HoldSaves = true };
        var processor = new DbOperationProcessor(new DbWorkerClient(new HttpClient(handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options), options, NullLogger<DbOperationProcessor>.Instance);
        await processor.StartAsync(CancellationToken.None);
        try
        {
            // 소비자는 둘이지만 같은 캐릭터라 같은 줄에 선다. 앞 요청이 끝나기 전에 뒤 요청이 시작되면 순서가 깨진 것이다.
            var first = processor.SaveAsync(Save(7), DbLane.Save, CancellationToken.None);
            var second = processor.SaveAsync(Save(7), DbLane.Save, CancellationToken.None);
            await handler.SaveStarted.Task;
            await Task.Delay(200);
            Assert.Equal(1, handler.MaxConcurrentSaves);

            handler.HoldSaves = false;
            handler.AllowSave.TrySetResult(true);
            await Task.WhenAll(first, second);
        }
        finally { await processor.StopAsync(CancellationToken.None); }
    }

    private static FieldOptions Options() => new()
    {
        WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key", SaveWorkers = 2,
    };

    private static PlayerSave Save(long characterId) => new(1, characterId, "field:test", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N"));
}
