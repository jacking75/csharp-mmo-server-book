using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>FieldRuntime을 한 틱씩 움직이며 DBWorker 왕복을 통제하는 단위 테스트 조립기.</summary>
internal sealed class FieldRuntimeFixture : IAsyncDisposable
{
    public FakeTimeProvider Time { get; } = new();
    public FakeDbWorkerHandler Handler { get; }
    public FieldRuntime Runtime { get; }
    public DbOperationProcessor Processor { get; }
    public FieldWorld World { get; }
    private bool _processorStarted;
    public FieldJoinRequest Admission { get; } = FieldFixtures.Admission();

    public FieldRuntimeFixture()
    {
        Handler = new FakeDbWorkerHandler(Time);
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
            MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, SaveIntervalSeconds = 5,
            DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key",
        };

        World = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), Time, options);
        var registry = new AdmissionRegistry(options, Time, World);
        var client = new DbWorkerClient(new HttpClient(Handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options);

        // 로직 스레드는 띄우지 않는다. 테스트가 RunTick으로 큐를 비우며 한 틱씩 움직인다. DB 스레드는 진짜로 띄운다.
        var logic = new LogicQueue();
        Processor = new DbOperationProcessor(client, logic, options, NullLogger<DbOperationProcessor>.Instance);
        Runtime = new FieldRuntime(
            registry, World, new AoiPublisher(World, options), new SkillCatalog(), FieldFixtures.Stats(), FieldFixtures.NpcTypes(),
            Processor, logic, options, Time, NullLogger<FieldRuntime>.Instance);
    }

    public Task JoinAsync() => JoinAsync(Admission);

    /// <summary>다른 캐릭터를 더 입장시킨다. 가짜 DBWorker는 캐릭터마다 lease를 따로 가진다.</summary>
    public async Task JoinAsync(FieldJoinRequest admission)
    {
        if (!_processorStarted)
        {
            _processorStarted = true;
            await Processor.StartAsync(CancellationToken.None);
        }

        var joining = Runtime.JoinAsync(admission, CancellationToken.None);
        await PumpAsync(joining);
        Assert.Equal(0, (await joining).Result);
    }

    public async Task PumpAsync(Task task)
    {
        for (var attempt = 0; !task.IsCompleted && attempt < 100; attempt++)
        {
            Runtime.RunTick(Time.GetTimestamp());
            await Task.Delay(1);
        }

        await task;
    }

    public ValueTask DisposeAsync() => new(Processor.StopAsync(CancellationToken.None));
}
