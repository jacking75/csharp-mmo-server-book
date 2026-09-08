using FieldServer.Infrastructure;
using SharedProtocol;
using SharedWorld;
using System.Collections.Concurrent;
using MemoryPack;

namespace FieldServer.World;

public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, DbOperationProcessor dbWorker, NpcClient npcClient, FieldOptions options, ILogger<FieldRuntime> logger) : BackgroundService
{
    private const int AttackDamage = 10;
    private const float AttackRangeSquared = 80f * 80f;

    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly DbOperationProcessor _dbWorker = dbWorker;
    private readonly NpcClient _npcClient = npcClient;
    private readonly FieldOptions _options = options;
    private readonly ILogger<FieldRuntime> _logger = logger;
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly ConcurrentQueue<FieldTransferRequest> _transferRequests = new();
    private readonly ConcurrentQueue<RoutedPublicPacket> _publicPackets = new();
    private readonly Dictionary<string, DateTimeOffset> _transferReservations = [];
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

    public async Task QueueClientPacketAsync(string gatewayInstanceId, string sessionId, string admissionId,
        long routeEpoch, byte[] publicPacket, CancellationToken token)
    {
        if (publicPacket.Length < PacketHeader.Size || publicPacket.Length > PacketHeader.MaxFrameSize) return;
        var player = await OnLoopAsync(() => _world.TryGet(admissionId, out var value)
            && value.Admission.GatewayInstanceId == gatewayInstanceId && value.Admission.SessionId == sessionId
            && value.RouteEpoch == routeEpoch ? value : null, token);
        if (player is null) return;

        var packetId = (PacketId)PacketHeader.ReadId(publicPacket);
        if (packetId == PacketId.EquipmentInventoryRequest)
        {
            await OnLoopAsync(() =>
            {
                QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
                return 0;
            }, token);
            return;
        }

        if (packetId == PacketId.AttackNpcRequest)
        {
            var attack = MemoryPackSerializer.Deserialize<AttackNpcRequest>(publicPacket);
            if (attack is null) return;
            var inRange = await OnLoopAsync(() =>
            {
                if (!_world.TryGet(admissionId, out var current) || current != player) return false;
                var npc = _world.NpcsFor(current.MapId).FirstOrDefault(value => value.NpcId == attack.NpcId);
                if (npc is null) return false;
                var dx = npc.X - current.X; var dy = npc.Y - current.Y;
                return dx * dx + dy * dy <= AttackRangeSquared;
            }, token);
            if (!inRange) return;
            var damageResult = await _npcClient.DamageAsync(attack.NpcId, player.Admission.CharacterId, AttackDamage, _options.WorldId, token);
            if (damageResult is null || !damageResult.Found || damageResult.RetaliationDamage <= 0) return;
            await OnLoopAsync(() =>
            {
                if (_world.TryGet(admissionId, out var current) && current == player)
                    current.ApplyDamage(damageResult.RetaliationDamage, _options.SpawnX, _options.SpawnY);
                return 0;
            }, token);
            return;
        }

        if (packetId != PacketId.ChangeEquipmentRequest) return;
        var request = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(publicPacket);
        if (request is null || !Guid.TryParseExact(request.CommandId, "N", out _)
            || !Enum.IsDefined((EquipmentSlotCode)request.Slot))
        {
            await OnLoopAsync(() =>
            {
                QueuePublic(player, new ChangeEquipmentResponse
                {
                    Result = (short)CharacterServiceResult.InvalidRequest,
                    CommandId = request?.CommandId ?? string.Empty,
                    State = player.Equipment,
                }, PacketId.ChangeEquipmentResponse);
                return 0;
            }, token);
            return;
        }

        var result = await _dbWorker.ChangeEquipmentAsync(player.CreateEquipmentSave(request), token);
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || current.RouteEpoch != routeEpoch) return 0;
            if (result.Result == 0 && result.Data is not null) current.ChangeEquipment(result.Data);
            QueuePublic(current, new ChangeEquipmentResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                State = current.Equipment,
            }, PacketId.ChangeEquipmentResponse);
            if (result.Result == 0)
            {
                foreach (var viewer in _world.Players.Where(value => value.MapId == current.MapId))
                    QueuePublic(viewer, new AppearanceChanged { CharacterId = current.Admission.CharacterId, Appearance = current.Appearance }, PacketId.AppearanceChanged);
            }
            return 0;
        }, token);
    }

    public Task<bool> QueueMoveAsync(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return false;
            _world.ApplyMove(admissionId, input, Environment.TickCount64);
            return true;
        }, token);

    public Task<bool> QueueNpcSnapshotAsync(NpcFieldSnapshot snapshot, CancellationToken token)
        => OnLoopAsync(() => _world.ApplyNpcSnapshot(snapshot), token);

    public Task<FieldTransferRequest[]> TakeTransfersAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() =>
        {
            var result = new List<FieldTransferRequest>();
            var deferred = new List<FieldTransferRequest>();
            while (_transferRequests.TryDequeue(out var request))
                (request.SessionId.Length > 0 && _world.TryGet(request.AdmissionId, out var player) && player.Admission.GatewayInstanceId == gatewayInstanceId ? result : deferred).Add(request);
            foreach (var request in deferred) _transferRequests.Enqueue(request);
            return result.ToArray();
        }, token);

    public Task<RoutedPublicPacket[]> TakePublicPacketsAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() =>
        {
            var result = new List<RoutedPublicPacket>();
            var deferred = new List<RoutedPublicPacket>();
            while (_publicPackets.TryDequeue(out var packet))
                (packet.GatewayInstanceId == gatewayInstanceId ? result : deferred).Add(packet);
            foreach (var packet in deferred) _publicPackets.Enqueue(packet);
            return result.ToArray();
        }, token);

    public Task<bool> PrepareTransferAsync(FieldTransferPrepareRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (request.WorldId != _options.WorldId || !_options.ServedMapIds.Contains(request.TargetMapId) || !Guid.TryParseExact(request.TransferId, "N", out _)) return false;
            if (_world.Players.Count >= _options.MaxCharacters) return false;
            _transferReservations[request.TransferId] = DateTimeOffset.UtcNow.AddSeconds(10);
            return true;
        }, token);

    public async Task<FieldJoinResponse> ActivateTransferAsync(FieldTransferCommitRequest transfer, FieldJoinRequest join, CancellationToken token)
    {
        var prepared = await OnLoopAsync(() => _transferReservations.Remove(transfer.TransferId, out var expiry) && expiry >= DateTimeOffset.UtcNow, token);
        return !prepared ? new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest } : await JoinAsync(join, token);
    }

    public async Task<bool> CommitTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
    {
        var player = await OnLoopAsync(() => _world.TryGet(transfer.AdmissionId, out var value) && value.Admission.GatewayInstanceId == transfer.GatewayInstanceId && value.Admission.SessionId == transfer.SessionId && value.RouteEpoch == transfer.RouteEpoch && value.Transferring ? value : null, token);
        if (player is null || !MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY)) return false;
        var saved = await _dbWorker.SaveAsync(player!.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY), token);
        if (saved.Result != 0 || saved.Data is null) { await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token); return false; }
        await _dbWorker.ReleaseAsync(player.CreateSave(), token);
        await OnLoopAsync(() => { _registry.Leave(transfer.GatewayInstanceId, transfer.AdmissionId); return 0; }, token);
        return true;
    }

    public Task<bool> CancelTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(transfer.AdmissionId, out var player)
                || player.Admission.GatewayInstanceId != transfer.GatewayInstanceId
                || player.Admission.SessionId != transfer.SessionId
                || player.RouteEpoch != transfer.RouteEpoch)
            {
                return false;
            }

            player.CancelTransfer();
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
            foreach (var player in _world.Players)
            {
                if (player.Transferring || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal) || !player.BeginTransfer()) continue;
                _transferRequests.Enqueue(new FieldTransferRequest { TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId, RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = portal.TargetMapId, TargetX = portal.TargetX, TargetY = portal.TargetY });
            }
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
        snapshot.Npcs = _world.NpcsFor(player.MapId);
        return new RoutedSnapshot(player.Admission.SessionId, player.Admission.AdmissionId, player.RouteEpoch, snapshot);
    }

    private void QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, packet));
    }
}

public sealed record RoutedSnapshot(string SessionId, string AdmissionId, long RouteEpoch, WorldSnapshot Snapshot);
public sealed record RoutedPublicPacket(string GatewayInstanceId, string SessionId, string AdmissionId, long RouteEpoch, byte[] Packet);
