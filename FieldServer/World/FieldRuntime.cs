using FieldServer.Infrastructure;
using SharedProtocol;
using SharedWorld;
using System.Collections.Concurrent;
using MemoryPack;

namespace FieldServer.World;

public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, SkillCatalog skills, DbOperationProcessor dbWorker, NpcClient npcClient, FieldOptions options, ILogger<FieldRuntime> logger) : BackgroundService
{
    private const int AttackDamage = 10;
    private const float AttackRangeSquared = 80f * 80f;

    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly SkillCatalog _skills = skills;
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

        if (packetId == PacketId.SkillListRequest)
        {
            await OnLoopAsync(() =>
            {
                QueuePublic(player, new SkillListResponse
                {
                    Result = (short)(_skills.Loaded ? 0 : (int)CharacterServiceResult.DatabaseFailure),
                    Skills = _skills.For(player.Appearance.ClassCode, player.Level),
                }, PacketId.SkillListResponse);
                return 0;
            }, token);
            return;
        }

        if (packetId == PacketId.UseSkillRequest)
        {
            var useSkill = MemoryPackSerializer.Deserialize<UseSkillRequest>(publicPacket);
            if (useSkill is not null) await UseSkillAsync(admissionId, player, useSkill, token);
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

    /// <summary>
    /// 스킬 사용은 Field 루프에서 검증하고 쿨다운을 시작한 뒤 효과를 적용한다.
    /// 검증에서 막히면 쿨다운을 쓰지 않고 시전자에게만 실패를 알린다.
    /// </summary>
    private async Task UseSkillAsync(string admissionId, PlayerState player, UseSkillRequest request, CancellationToken token)
    {
        var accepted = await OnLoopAsync(() => AcceptSkill(admissionId, player, request), token);
        if (accepted.Skill is null)
        {
            await OnLoopAsync(() => { QueueSkillUsed(player, player, request.SkillId, request.TargetNpcId, accepted.Result, 0, 0); return 0; }, token);
            return;
        }

        var skill = accepted.Skill;
        var result = SkillUseResult.None;
        var amount = 0;

        switch ((SkillKind)skill.Kind)
        {
            case SkillKind.Damage:
                var damage = await _npcClient.DamageAsync(request.TargetNpcId, player.Admission.CharacterId, accepted.Power, _options.WorldId, token);
                if (damage is null || !damage.Found) { result = SkillUseResult.Failed; break; }
                amount = accepted.Power;
                if (damage.RetaliationDamage > 0)
                {
                    await OnLoopAsync(() =>
                    {
                        if (_world.TryGet(admissionId, out var current) && current == player)
                            current.ApplyDamage(damage.RetaliationDamage, _options.SpawnX, _options.SpawnY);
                        return 0;
                    }, token);
                }
                break;
            case SkillKind.Heal:
                amount = await OnLoopAsync(() => player.Heal(skill.Power), token);
                break;
            default:
                await OnLoopAsync(() => { player.ApplyBuff(skill, Environment.TickCount64); return 0; }, token);
                amount = skill.BuffValue;
                break;
        }

        await OnLoopAsync(() =>
        {
            IEnumerable<PlayerState> viewers = result == SkillUseResult.None
                ? _world.Players.Where(value => value.MapId == player.MapId)
                : [player];
            foreach (var viewer in viewers)
                QueueSkillUsed(viewer, player, skill.SkillId, request.TargetNpcId, result, amount, skill.CooldownMs);
            return 0;
        }, token);
    }

    // Field 루프에서만 호출한다. 통과하면 쿨다운이 시작되고 적용할 스킬과 최종 위력을 돌려준다.
    private (SkillUseResult Result, SkillData? Skill, int Power) AcceptSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player || player.Transferring) return (SkillUseResult.Failed, null, 0);
        if (!_skills.TryGet(request.SkillId, out var skill)) return (SkillUseResult.UnknownSkill, null, 0);
        if (!skill.Allows(player.Appearance.ClassCode, player.Level)) return (SkillUseResult.NotLearned, null, 0);

        var now = Environment.TickCount64;
        if (!player.SkillReady(skill.SkillId, now)) return (SkillUseResult.Cooling, null, 0);

        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            var npc = _world.NpcsFor(player.MapId).FirstOrDefault(value => value.NpcId == request.TargetNpcId);
            if (npc is null) return (SkillUseResult.NoTarget, null, 0);
            var dx = npc.X - player.X; var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > skill.Range * skill.Range) return (SkillUseResult.OutOfRange, null, 0);
        }

        player.StartCooldown(skill.SkillId, skill.CooldownMs, now);
        // 공격력 버프는 스킬 위력을 백분율만큼 올린다.
        return (SkillUseResult.None, skill, skill.Power + skill.Power * player.BuffValue(SkillBuffKind.AttackPower) / 100);
    }

    private void QueueSkillUsed(PlayerState viewer, PlayerState caster, int skillId, long targetNpcId, SkillUseResult result, int amount, int cooldownMs)
        => QueuePublic(viewer, new SkillUsed
        {
            CharacterId = caster.Admission.CharacterId,
            SkillId = skillId,
            TargetNpcId = targetNpcId,
            Result = (short)result,
            Amount = amount,
            CooldownMs = cooldownMs,
        }, PacketId.SkillUsed);

    // 스킬 정의는 Master DB가 원본이다. 시작할 때 한 번 읽고 실패하면 이 Field에서는 스킬을 쓸 수 없다.
    private async Task LoadSkillsAsync(CancellationToken token)
    {
        try
        {
            for (var attempt = 1; attempt <= 3 && !token.IsCancellationRequested; attempt++)
            {
                var loaded = await _dbWorker.SkillsAsync(_options.WorldId, token);
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    _skills.Load(loaded.Data.Skills);
                    _logger.LogInformation("Skill catalog loaded. Count={Count}", loaded.Data.Skills.Count);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
            _logger.LogWarning("Skill catalog load failed. Skills are unavailable on this field.");
        }
        catch (OperationCanceledException) { }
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
        // 스킬 정의는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        _ = LoadSkillsAsync(token);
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
