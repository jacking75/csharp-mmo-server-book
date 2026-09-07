using System.Threading.Channels;
using SharedProtocol;

namespace FieldServer.Infrastructure;

// Field 루프와 DBWorker HTTP 왕복을 분리한다. 완료 결과만 호출자에게 돌려준다.
public sealed class DbOperationProcessor(DbWorkerClient client) : BackgroundService
{
    private readonly DbWorkerClient _client = client;
    private readonly Channel<Func<CancellationToken, Task>> _operations = Channel.CreateBounded<Func<CancellationToken, Task>>(64);

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(FieldJoinRequest request, string owner, CancellationToken token)
        => EnqueueAsync(stop => _client.AcquireAsync(request, owner, stop), token);

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.SaveAsync(state, stop), token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.ReleaseAsync(state, stop), token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var operation in _operations.Reader.ReadAllAsync(stoppingToken)) await operation(stoppingToken);
    }

    private async Task<T> EnqueueAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _operations.Writer.WriteAsync(async stop =>
        {
            try { completion.TrySetResult(await operation(stop)); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }, token);
        return await completion.Task.WaitAsync(token);
    }
}
