using FieldServer.Infrastructure;
using SharedProtocol;
using System.Collections.Concurrent;

namespace FieldServer.World;

public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, DbOperationProcessor dbWorker, FieldOptions options, ILogger<FieldRuntime> logger) : BackgroundService
{
    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly DbOperationProcessor _dbWorker = dbWorker;
    private readonly FieldOptions _options = options;
    private readonly ILogger<FieldRuntime> _logger = logger;
    private readonly ConcurrentQueue<Action> _commands = new();
    private long _tick;

    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        var existing = await OnLoopAsync(() => _registry.TryGetJoin(request, out var response) ? response : null, token);
        if (existing is not null) return existing;
        var owner = $"field:{request.GatewayInstanceId}:{request.AdmissionId}";
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = await OnLoopAsync(() => _registry.Join(request, acquired.Data), token);
        if (response.Result != 0)
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY), token);
        return response;
    }

    public void QueueMove(string admissionId, MoveInput input)
        => _commands.Enqueue(() => _world.ApplyMove(admissionId, input, Environment.TickCount64));

    public Task<bool> QueueMoveAsync(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return false;
            _world.ApplyMove(admissionId, input, Environment.TickCount64);
            return true;
        }, token);

    public Task<RoutedSnapshot[]> GetSnapshotsAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() => _world.Players.Where(player => player.Admission.GatewayInstanceId == gatewayInstanceId)
            .Select(player => CreateRoutedSnapshot(player)).ToArray(), token);

    public async Task<bool> LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
    {
        var player = await OnLoopAsync(() => _registry.Leave(gatewayInstanceId, admissionId), token);
        if (player is null) return true;
        if (!await PersistAsync(player, token)) return false;
        await _dbWorker.ReleaseAsync(player.CreateSave(), token);
        return true;
    }

    public async Task CleanExpiredAsync(CancellationToken token)
    {
        var expired = await OnLoopAsync(_registry.TakeExpired, token);
        foreach (var player in expired)
        {
            await PersistAsync(player, token);
            await _dbWorker.ReleaseAsync(player.CreateSave(), token);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var nextSave = DateTimeOffset.UtcNow.AddSeconds(_options.SaveIntervalSeconds);
        while (await timer.WaitForNextTickAsync(token))
        {
            while (_commands.TryDequeue(out var command)) command();
            _world.Tick(Environment.TickCount64);
            Interlocked.Increment(ref _tick);
            if (DateTimeOffset.UtcNow < nextSave) continue;
            nextSave = DateTimeOffset.UtcNow.AddSeconds(_options.SaveIntervalSeconds);
            foreach (var player in _world.Players)
                if (player.TryBeginSave(out var save)) _ = PersistInBackgroundAsync(player, save, token);
        }
    }

    private async Task PersistInBackgroundAsync(PlayerState player, PlayerSave save, CancellationToken token)
    {
        await PersistAsync(player, save, token);
    }

    private async Task<bool> PersistAsync(PlayerState player, CancellationToken token)
    {
        return await PersistAsync(player, player.CreateSave(), token);
    }

    private async Task<bool> PersistAsync(PlayerState player, PlayerSave save, CancellationToken token)
    {
        var saved = await _dbWorker.SaveAsync(save, token);
        if (saved.Result == 0 && saved.Data is not null)
        {
            _commands.Enqueue(() => player.Saved(saved.Data, save));
            return true;
        }
        _commands.Enqueue(() => player.SaveFailed());
        _logger.LogWarning("Player runtime save failed. Character={CharacterId} Result={Result}", player.Admission.CharacterId, saved.Result);
        return false;
    }

    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Enqueue(() => { try { completion.SetResult(operation()); } catch (Exception exception) { completion.SetException(exception); } });
        return completion.Task.WaitAsync(token);
    }

    private RoutedSnapshot CreateRoutedSnapshot(PlayerState player)
    {
        var snapshot = _world.Snapshot(Interlocked.Read(ref _tick));
        snapshot.MapId = player.MapId;
        snapshot.RouteEpoch = player.RouteEpoch;
        return new RoutedSnapshot(player.Admission.SessionId, player.Admission.AdmissionId, player.RouteEpoch, snapshot);
    }
}

public sealed record RoutedSnapshot(string SessionId, string AdmissionId, long RouteEpoch, WorldSnapshot Snapshot);
