using System.Threading.Channels;
using SharedProtocol;

namespace FieldServer.Infrastructure;

// Field 루프와 DBWorker HTTP 왕복을 분리한다. 완료 결과만 호출자에게 돌려준다.
public sealed class DbOperationProcessor(DbWorkerClient client) : BackgroundService
{
    private readonly DbWorkerClient _client = client;
    private readonly Channel<Func<CancellationToken, Task>> _operations = Channel.CreateBounded<Func<CancellationToken, Task>>(64);

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(FieldJoinRequest request, string owner, CancellationToken token)
        => EnqueueAsync(stop => _client.AcquireAsync(request, owner, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.SaveAsync(state, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.ReleaseAsync(state, stop), Overloaded<object>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(int worldId, long characterId, CancellationToken token)
        => EnqueueAsync(stop => _client.LoadEquipmentAsync(worldId, characterId, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => EnqueueAsync(stop => _client.ChangeEquipmentAsync(request, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<SkillCatalogData>> SkillsAsync(int worldId, CancellationToken token)
        => EnqueueAsync(stop => _client.SkillsAsync(worldId, stop), Overloaded<SkillCatalogData>(), token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var operation in _operations.Reader.ReadAllAsync(stoppingToken)) await operation(stoppingToken);
    }

    private async Task<T> EnqueueAsync<T>(Func<CancellationToken, Task<T>> operation, T overloaded, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_operations.Writer.TryWrite(async stop =>
        {
            try { completion.TrySetResult(await operation(stop)); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }))
        {
            return overloaded;
        }
        return await completion.Task.WaitAsync(token);
    }

    private static CharacterServiceResponse<T> Overloaded<T>()
        => new() { Result = (int)CharacterServiceResult.Overloaded };
}
