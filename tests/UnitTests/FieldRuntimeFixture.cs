using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>FieldRuntime을 한 틱씩 움직이며 DBWorker 왕복을 통제하는 단위 테스트 조립기(V01).</summary>
internal sealed class FieldRuntimeFixture : IAsyncDisposable
{
    public FakeTimeProvider Time { get; } = new();
    public FakeDbWorkerHandler Handler { get; } = new();
    public FieldRuntime Runtime { get; }
    public DbOperationProcessor Processor { get; }
    public FieldWorld World { get; }
    public FieldJoinRequest Admission { get; } = FieldFixtures.Admission();

    public FieldRuntimeFixture()
    {
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
            MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, SaveIntervalSeconds = 5,
            DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key",
        };
        World = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), Time, options);
        var registry = new AdmissionRegistry(options, Time, World);
        var client = new DbWorkerClient(new HttpClient(Handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options);
        Processor = new DbOperationProcessor(client, options, NullLogger<DbOperationProcessor>.Instance);
        Runtime = new FieldRuntime(registry, World, new AoiPublisher(World, options), new SkillCatalog(), FieldFixtures.Stats(), FieldFixtures.NpcTypes(), Processor, options, Time, NullLogger<FieldRuntime>.Instance);
    }

    public async Task JoinAsync()
    {
        await Processor.StartAsync(CancellationToken.None);
        var joining = Runtime.JoinAsync(Admission, CancellationToken.None);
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
