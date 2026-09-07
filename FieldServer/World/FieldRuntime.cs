using FieldServer.Infrastructure;
using SharedProtocol;

namespace FieldServer.World;

public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, DbWorkerClient dbWorker, FieldOptions options, ILogger<FieldRuntime> logger) : BackgroundService
{
    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly DbWorkerClient _dbWorker = dbWorker;
    private readonly FieldOptions _options = options;
    private readonly ILogger<FieldRuntime> _logger = logger;
    private long _tick;

    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        if (_registry.TryGetJoin(request, out var existing)) return existing;
        var owner = $"field:{request.GatewayInstanceId}:{request.AdmissionId}";
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = _registry.Join(request, acquired.Data);
        if (response.Result != 0)
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY), token);
        return response;
    }

    public async Task LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
    {
        var player = _registry.Leave(gatewayInstanceId, admissionId);
        if (player is null) return;
        await PersistAsync(player, token);
        await _dbWorker.ReleaseAsync(player.CreateSave(), token);
    }

    public async Task CleanExpiredAsync(CancellationToken token)
    {
        foreach (var player in _registry.TakeExpired())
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
            _world.Tick(Environment.TickCount64);
            Interlocked.Increment(ref _tick);
            if (DateTimeOffset.UtcNow < nextSave) continue;
            nextSave = DateTimeOffset.UtcNow.AddSeconds(_options.SaveIntervalSeconds);
            foreach (var player in _world.Players.Where(player => player.Dirty)) await PersistAsync(player, token);
        }
    }

    private async Task PersistAsync(PlayerState player, CancellationToken token)
    {
        var saved = await _dbWorker.SaveAsync(player.CreateSave(), token);
        if (saved.Result == 0 && saved.Data is not null) player.Saved(saved.Data);
        else _logger.LogWarning("Player runtime save failed. Character={CharacterId} Result={Result}", player.Admission.CharacterId, saved.Result);
    }
}
