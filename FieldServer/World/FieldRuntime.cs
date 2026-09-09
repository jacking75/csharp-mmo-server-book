using FieldServer.Infrastructure;
using SharedProtocol;
using SharedWorld;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MemoryPack;

namespace FieldServer.World;

public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, SkillCatalog skills, StatCatalog stats, NpcTypeCatalog npcTypes, DbOperationProcessor dbWorker, FieldOptions options, TimeProvider time, ILogger<FieldRuntime> logger, FieldMetrics? metrics = null) : BackgroundService
{
    private static readonly TimeSpan TickPeriod = FieldWorld.TickPeriod;

    // 루프가 50ms마다 큐를 비우므로 이보다 쌓였다면 이미 감당하지 못하는 상태다. 더 받지 않고 거절한다.
    private const int MaxPendingCommands = 4096;
    private const int MaxPendingPublicPackets = 4096;
    private const int MaxPendingTransferRequests = 256;

    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly SkillCatalog _skills = skills;
    private readonly StatCatalog _stats = stats;
    private readonly NpcTypeCatalog _npcTypes = npcTypes;
    private readonly DbOperationProcessor _dbWorker = dbWorker;
    private readonly FieldOptions _options = options;
    private readonly TimeProvider _time = time;
    private readonly ILogger<FieldRuntime> _logger = logger;
    private readonly FieldMetrics _metrics = metrics ?? new FieldMetrics();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly ConcurrentQueue<(FieldTransferRequest Request, long EnqueuedAt)> _transferRequests = new();
    private readonly ConcurrentQueue<RoutedPublicPacket> _publicPackets = new();
    private readonly Dictionary<string, DateTimeOffset> _transferReservations = [];
    private long _tick;
    private long _lastTickAt;
    private long _droppedQueueItems;
    private long _rejectedQueueItems;

    private TimeSpan DeferredItemLifetime => TimeSpan.FromMilliseconds(_options.DeferredItemLifetimeMs);
    private TimeSpan ReviveWait => TimeSpan.FromSeconds(_options.ReviveWaitSeconds);

    /// <summary>주인 Gateway가 가져가지 않아 수명이 지나 버린 큐 항목 수.</summary>
    public long DroppedQueueItems => Interlocked.Read(ref _droppedQueueItems);

    /// <summary>큐 상한을 넘겨 거절한 항목 수.</summary>
    public long RejectedQueueItems => Interlocked.Read(ref _rejectedQueueItems);

    /// <summary>
    /// 마지막 틱이 시작된 뒤로 지난 시간. 아직 첫 틱을 돌지 않았으면 null이다.
    /// 헬스체크(M03)가 게임 루프의 생사를 이 값 하나로 본다. 눈금은 루프가 쓰는 것과 같은 TimeProvider다.
    /// </summary>
    public TimeSpan? SinceLastTick
    {
        get
        {
            var lastTickAt = Interlocked.Read(ref _lastTickAt);
            return lastTickAt == 0 ? null : _time.GetElapsedTime(lastTickAt);
        }
    }

    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        var existing = await OnLoopAsync(() => _registry.TryGetJoin(request, out var response) ? response : null, token);
        if (existing is not null) return existing;
        var owner = $"field:{request.GatewayInstanceId}:{request.AdmissionId}";
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = await OnLoopAsync(() => _registry.Join(request, acquired.Data), token);
        if (response.Result != 0)
        {
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY, acquired.Data.Hp, acquired.Data.DeadAtUnixMs), token);
            return response;
        }

        // 입장 직후 레벨·경험치·골드와 합산된 능력치를 한 번 알려 준다. 클라이언트는 이 값으로 상태창을 채운다.
        await OnLoopAsync(() =>
        {
            if (_world.TryGet(request.AdmissionId, out var player)) QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            return 0;
        }, token);
        return response;
    }

    public void QueueMove(string admissionId, MoveInput input)
        => _commands.Enqueue(() => _world.ApplyMove(admissionId, input, _time.GetTimestamp()));

    public async Task QueueClientPacketAsync(string gatewayInstanceId, string sessionId, string admissionId,
        long routeEpoch, byte[] publicPacket, CancellationToken token)
    {
        if (publicPacket.Length < PacketHeader.Size || publicPacket.Length > PacketHeader.MaxFrameSize) return;
        var player = await OnLoopAsync(() => _world.TryGet(admissionId, out var value)
            && value.Admission.GatewayInstanceId == gatewayInstanceId && value.Admission.SessionId == sessionId
            && value.RouteEpoch == routeEpoch ? value : null, token);
        if (player is null) return;

        switch ((PacketId)PacketHeader.ReadId(publicPacket))
        {
            case PacketId.EquipmentInventoryRequest:
                await OnLoopAsync(() =>
                {
                    QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
                    return 0;
                }, token);
                return;

            case PacketId.SkillListRequest:
                await OnLoopAsync(() => { QueueSkillList(player); return 0; }, token);
                return;

            case PacketId.UseSkillRequest:
                var useSkill = MemoryPackSerializer.Deserialize<UseSkillRequest>(publicPacket);
                if (useSkill is not null) await UseSkillAsync(admissionId, player, useSkill, token);
                return;

            case PacketId.AttackNpcRequest:
                var attack = MemoryPackSerializer.Deserialize<AttackNpcRequest>(publicPacket);
                if (attack is not null) await AttackNpcAsync(admissionId, player, attack.NpcId, token);
                return;

            case PacketId.ReviveRequest:
                await ReviveAsync(admissionId, player, token);
                return;

            case PacketId.DiscardItemRequest:
                var discard = MemoryPackSerializer.Deserialize<DiscardItemRequest>(publicPacket);
                if (discard is not null) await DiscardItemAsync(admissionId, player, discard, routeEpoch, token);
                return;

            case PacketId.ChangeEquipmentRequest:
                var change = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(publicPacket);
                if (change is not null) await ChangeEquipmentAsync(admissionId, player, change, routeEpoch, token);
                return;

            default:
                return;
        }
    }

    // ---- 전투 (G02, G05) --------------------------------------------------------------------
    // 피해 계산과 NPC HP는 모두 이 프로세스 안에 있다. 공격 한 번에 서버 간 왕복이 없다.

    private async Task AttackNpcAsync(string admissionId, PlayerState player, long npcId, CancellationToken token)
    {
        var kill = await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || player.Dead || player.Transferring) return null;
            var now = _time.GetTimestamp();
            if (!player.AttackReady(now)) return null;
            if (!_world.TryGetNpc(npcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) return null;
            var dx = npc.X - player.X;
            var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > player.AttackRange * player.AttackRange) return null;

            player.StartAttackCooldown(now);
            return Strike(player, npc, player.Attack, now);
        }, token);

        if (kill is not null) await GrantKillRewardAsync(admissionId, player, kill, token);
    }

    /// <summary>Field 루프에서만 호출한다. NPC에 피해를 넣고, 살아 있으면 반격을 받는다. 처치했으면 처치 정보를 돌려준다.</summary>
    private Kill? Strike(PlayerState player, FieldNpc npc, int attackPower, long timestamp)
    {
        var dealt = npc.TakeDamage(CombatFormula.Damage(attackPower, npc.Type.Defence), timestamp);
        if (dealt == 0) return null;
        if (npc.Alive) { Retaliate(player, npc, timestamp); return null; }
        return new Kill(npc.NpcId, npc.Type, npc.DeathSequence);
    }

    /// <summary>NPC는 맞았을 때만 반격한다. 추적·선공 AI는 넣지 않는다.</summary>
    private void Retaliate(PlayerState player, FieldNpc npc, long timestamp)
    {
        if (!npc.TryBeginAttack(timestamp)) return;
        player.ApplyDamage(CombatFormula.Damage(npc.Type.Attack, player.Defence), _time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        if (died) OnPlayerDied(player, npc.NpcId);
    }

    // 사망은 같은 맵 전체에 알리고 즉시 저장한다. 저장이 늦으면 "죽자마자 재접속"으로 사망을 지울 수 있다(G03).
    private void OnPlayerDied(PlayerState player, long killerNpcId)
    {
        foreach (var viewer in _world.Players.Where(value => value.MapId == player.MapId))
            QueuePublic(viewer, new PlayerDied { CharacterId = player.Admission.CharacterId, KillerNpcId = killerNpcId, ReviveWaitMs = (int)ReviveWait.TotalMilliseconds }, PacketId.PlayerDied);
        _logger.LogInformation("Player died. Character={CharacterId} Npc={NpcId}", player.Admission.CharacterId, killerNpcId);
        if (player.TryBeginSave(out var save)) _ = PersistAsync(player, save, CancellationToken.None);
    }

    /// <summary>
    /// 처치 보상은 DBWorker에 한 트랜잭션으로 요청한다. RequestId는 처치마다 하나로 정해지므로
    /// 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다(G04).
    /// </summary>
    private async Task GrantKillRewardAsync(string admissionId, PlayerState player, Kill kill, CancellationToken token)
    {
        var drops = _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared);
        var reward = await _dbWorker.RewardAsync(new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence),
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            ItemCodes = [.. drops],
        }, token);

        if (reward.Result != 0 || reward.Data is null)
        {
            _logger.LogWarning("Kill reward failed. Character={CharacterId} Npc={NpcId} Result={Result}", player.Admission.CharacterId, kill.NpcId, reward.Result);
            return;
        }

        var granted = reward.Data.GrantedItemCodes.Count > 0;
        // 아이템이 실제로 들어갔을 때만 인벤토리를 다시 읽는다. 경험치·골드만 얻은 처치는 DB 왕복이 한 번뿐이다.
        var equipment = granted ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;

        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            var leveledUp = reward.Data.LeveledUp;
            current.ApplyReward(reward.Data);
            if (equipment is { Result: 0, Data: not null })
            {
                current.ChangeEquipment(equipment.Data);
                QueuePublic(current, new EquipmentInventoryResponse { Result = 0, State = current.Equipment }, PacketId.EquipmentInventoryResponse);
            }

            foreach (var viewer in _world.Players.Where(value => value.MapId == current.MapId))
            {
                QueuePublic(viewer, new NpcKilled
                {
                    NpcId = kill.NpcId,
                    KillerCharacterId = current.Admission.CharacterId,
                    Exp = kill.Type.ExpReward,
                    Gold = kill.Type.GoldReward,
                    ItemCodes = [.. reward.Data.GrantedItemCodes],
                    InventoryFull = reward.Data.InventoryFull,
                    RespawnMs = kill.Type.RespawnMs,
                }, PacketId.NpcKilled);
            }

            QueuePublic(current, current.Progress(), PacketId.CharacterProgress);
            // 레벨업으로 스킬을 배웠으면 새 목록을 그 자리에서 보낸다. 클라이언트가 다시 물어볼 필요가 없다(G06).
            if (leveledUp) QueueSkillList(current);
            return 0;
        }, token);
    }

    /// <summary>처치 하나를 가리키는 32자리 멱등 키. 같은 NPC의 같은 죽음이면 언제 다시 보내도 같은 값이다.</summary>
    public static string KillRequestId(int worldId, long npcId, long deathSequence)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"kill:{worldId}:{npcId}:{deathSequence}")).AsSpan(0, 16)).ToLowerInvariant();

    // ---- 사망과 부활 (G03) ------------------------------------------------------------------

    private async Task ReviveAsync(string admissionId, PlayerState player, CancellationToken token)
    {
        var revived = await OnLoopAsync<(ReviveResult Result, bool Accepted)>(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || !player.Dead) return (ReviveResult.NotDead, false);
            var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            if (!player.ReviveReady(ReviveWait, now)) return (ReviveResult.TooEarly, false);

            var (x, y) = SpawnOf(player.MapId);
            player.Revive(x, y);
            foreach (var viewer in _world.Players.Where(value => value.MapId == player.MapId))
                QueuePublic(viewer, new PlayerRevived { Result = (short)ReviveResult.None, CharacterId = player.Admission.CharacterId, Hp = player.Hp, X = player.X, Y = player.Y }, PacketId.PlayerRevived);
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            return (ReviveResult.None, true);
        }, token);

        if (revived.Accepted)
        {
            // 부활도 사망과 같이 즉시 저장한다. 그러지 않으면 부활 직후 프로세스가 죽었을 때 다시 시체가 된다.
            if (await OnLoopAsync(() => player.TryBeginSave(out var save) ? save : null, token) is { } save) await PersistAsync(player, save, token);
            return;
        }

        await OnLoopAsync(() =>
        {
            QueuePublic(player, new PlayerRevived { Result = (short)revived.Result, CharacterId = player.Admission.CharacterId, Hp = player.Hp, X = player.X, Y = player.Y }, PacketId.PlayerRevived);
            return 0;
        }, token);
    }

    private (float X, float Y) SpawnOf(int mapId)
        => mapId == _options.MapId || !MapCatalog.TryGet(mapId, out var map) ? (_options.SpawnX, _options.SpawnY) : (map.SpawnX, map.SpawnY);

    // ---- 인벤토리 (G05) ---------------------------------------------------------------------

    private async Task DiscardItemAsync(string admissionId, PlayerState player, DiscardItemRequest request, long routeEpoch, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.CharacterItemId <= 0)
        {
            await OnLoopAsync(() =>
            {
                QueuePublic(player, new DiscardItemResponse { Result = (short)CharacterServiceResult.InvalidRequest, CommandId = request.CommandId, State = player.Equipment }, PacketId.DiscardItemResponse);
                return 0;
            }, token);
            return;
        }

        var result = await _dbWorker.DiscardItemAsync(new ItemDiscardRequest
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            CharacterItemId = request.CharacterItemId,
        }, token);

        var equipment = result.Result == 0 ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || current.RouteEpoch != routeEpoch) return 0;
            if (equipment is { Result: 0, Data: not null }) current.ChangeEquipment(equipment.Data);
            QueuePublic(current, new DiscardItemResponse { Result = (short)result.Result, CommandId = request.CommandId, State = current.Equipment }, PacketId.DiscardItemResponse);
            return 0;
        }, token);
    }

    private async Task ChangeEquipmentAsync(string admissionId, PlayerState player, ChangeEquipmentRequest request, long routeEpoch, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((EquipmentSlotCode)request.Slot))
        {
            await OnLoopAsync(() =>
            {
                QueuePublic(player, new ChangeEquipmentResponse
                {
                    Result = (short)CharacterServiceResult.InvalidRequest,
                    CommandId = request.CommandId,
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
            if (result.Result != 0) return 0;
            // 장비가 바뀌면 능력치 합계도 바뀐다. 시전자에게 새 능력치를, 같은 맵에는 외형을 알린다(G02).
            QueuePublic(current, current.Progress(), PacketId.CharacterProgress);
            foreach (var viewer in _world.Players.Where(value => value.MapId == current.MapId))
                QueuePublic(viewer, new AppearanceChanged { CharacterId = current.Admission.CharacterId, Appearance = current.Appearance }, PacketId.AppearanceChanged);
            return 0;
        }, token);
    }

    /// <summary>
    /// 스킬 사용은 Field 루프에서 검증하고 쿨다운을 시작한 뒤 효과를 적용한다.
    /// 검증에서 막히면 쿨다운을 쓰지 않고 시전자에게만 실패를 알린다.
    /// </summary>
    private async Task UseSkillAsync(string admissionId, PlayerState player, UseSkillRequest request, CancellationToken token)
    {
        var kill = await OnLoopAsync(() => ApplySkill(admissionId, player, request), token);
        if (kill is not null) await GrantKillRewardAsync(admissionId, player, kill, token);
    }

    // Field 루프에서만 호출한다. 검증·쿨다운·효과 적용·브로드캐스트가 한 틱 안에서 끝난다. 처치했으면 그 정보를 돌려준다.
    private Kill? ApplySkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        var accepted = AcceptSkill(admissionId, player, request);
        if (accepted.Skill is null)
        {
            QueueSkillUsed(player, player, request.SkillId, request.TargetNpcId, accepted.Result, 0, 0);
            return null;
        }

        var skill = accepted.Skill;
        var now = _time.GetTimestamp();
        var result = SkillUseResult.None;
        var amount = 0;
        Kill? kill = null;

        switch ((SkillKind)skill.Kind)
        {
            case SkillKind.Damage:
                if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || !npc.Alive) { result = SkillUseResult.Failed; break; }
                // 스킬 위력은 기본 공격력에 더해진다. 방어를 빼는 공식은 기본 공격과 같은 것을 쓴다.
                var hpBefore = npc.Hp;
                kill = Strike(player, npc, accepted.Power, now);
                amount = hpBefore - npc.Hp;
                break;
            case SkillKind.Heal:
                amount = player.Heal(skill.Power);
                break;
            default:
                player.ApplyBuff(skill, now);
                amount = skill.BuffValue;
                break;
        }

        IEnumerable<PlayerState> viewers = result == SkillUseResult.None
            ? _world.Players.Where(value => value.MapId == player.MapId)
            : [player];
        foreach (var viewer in viewers)
            QueueSkillUsed(viewer, player, skill.SkillId, request.TargetNpcId, result, amount, skill.CooldownMs);
        return kill;
    }

    // Field 루프에서만 호출한다. 통과하면 쿨다운이 시작되고 적용할 스킬과 최종 위력을 돌려준다.
    private (SkillUseResult Result, SkillData? Skill, int Power) AcceptSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player || player.Transferring || player.Dead) return (SkillUseResult.Failed, null, 0);
        if (!_skills.TryGet(request.SkillId, out var skill)) return (SkillUseResult.UnknownSkill, null, 0);
        // 직업·레벨 조건에 더해 이 캐릭터가 실제로 배운 스킬인지 본다(G06).
        if (!skill.Allows(player.Appearance.ClassCode, player.Level) || !player.HasLearned(skill.SkillId)) return (SkillUseResult.NotLearned, null, 0);

        var now = _time.GetTimestamp();
        if (!player.SkillReady(skill.SkillId, now)) return (SkillUseResult.Cooling, null, 0);

        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) return (SkillUseResult.NoTarget, null, 0);
            var dx = npc.X - player.X; var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > skill.Range * skill.Range) return (SkillUseResult.OutOfRange, null, 0);
        }

        player.StartCooldown(skill.SkillId, skill.CooldownMs, now);
        // 스킬 위력은 캐릭터의 공격력 위에 얹힌다. 공격력 버프는 이미 Attack에 반영되어 있다.
        return (SkillUseResult.None, skill, player.Attack + skill.Power);
    }

    private void QueueSkillList(PlayerState player)
        => QueuePublic(player, new SkillListResponse
        {
            Result = (short)(_skills.Loaded ? 0 : (int)CharacterServiceResult.DatabaseFailure),
            Skills = _skills.Learned(player.LearnedSkills),
        }, PacketId.SkillListResponse);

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

    /// <summary>
    /// 스킬·전투 수치와 NPC 배치는 모두 DB가 원본이다. 시작할 때 한 번 읽는다.
    /// 실패해도 루프는 그대로 돌고, 기본값으로 최소한의 전투는 가능하다.
    /// </summary>
    private async Task LoadCatalogsAsync(CancellationToken token)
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
                    break;
                }
                if (attempt == 3) _logger.LogWarning("Skill catalog load failed. Skills are unavailable on this field.");
                else await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }

            for (var attempt = 1; attempt <= 3 && !token.IsCancellationRequested; attempt++)
            {
                var loaded = await _dbWorker.CombatCatalogAsync(_options.WorldId, token);
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    _stats.Load(loaded.Data.ClassStats, loaded.Data.LevelExps);
                    _npcTypes.Load(loaded.Data.NpcTypes, loaded.Data.Drops);
                    _logger.LogInformation("Combat catalog loaded. ClassStats={ClassStats} NpcTypes={NpcTypes} Drops={Drops}",
                        loaded.Data.ClassStats.Count, loaded.Data.NpcTypes.Count, loaded.Data.Drops.Count);
                    break;
                }
                if (attempt == 3) _logger.LogWarning("Combat catalog load failed. Field falls back to built-in stats.");
                else await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }

            // NPC 배치는 전투 수치보다 뒤에 읽어야 한다. NPC의 최대 HP가 NpcType 표에서 오기 때문이다.
            for (var attempt = 1; attempt <= 3 && !token.IsCancellationRequested; attempt++)
            {
                var loaded = await _dbWorker.NpcSpawnsAsync(_options.WorldId, _options.ServedMapIds, token);
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    await OnLoopAsync(() => { _world.LoadNpcs(loaded.Data.Npcs); return 0; }, token);
                    _logger.LogInformation("NPC spawns loaded. Count={Count} Maps={Maps}", _world.NpcCount, string.Join(",", _options.ServedMapIds));
                    return;
                }
                if (attempt == 3) _logger.LogWarning("NPC spawn load failed. This field has no NPCs.");
                else await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
        }
        catch (OperationCanceledException) { }
    }

    public Task<bool> QueueMoveAsync(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return false;
            _world.ApplyMove(admissionId, input, _time.GetTimestamp());
            return true;
        }, token);

    public Task<FieldTransferRequest[]> TakeTransfersAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() =>
        {
            var now = _time.GetTimestamp();
            var result = new List<FieldTransferRequest>();
            var deferred = new List<(FieldTransferRequest Request, long EnqueuedAt)>();
            var dropped = 0;
            while (_transferRequests.TryDequeue(out var queued))
            {
                if (queued.Request.SessionId.Length > 0 && _world.TryGet(queued.Request.AdmissionId, out var player) && player.Admission.GatewayInstanceId == gatewayInstanceId) result.Add(queued.Request);
                else if (_time.GetElapsedTime(queued.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(queued);
                else dropped++;
            }
            foreach (var queued in deferred) _transferRequests.Enqueue(queued);
            ReportDropped("transfer request", dropped);
            return result.ToArray();
        }, token);

    public Task<RoutedPublicPacket[]> TakePublicPacketsAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() =>
        {
            var now = _time.GetTimestamp();
            var result = new List<RoutedPublicPacket>();
            var deferred = new List<RoutedPublicPacket>();
            var dropped = 0;
            while (_publicPackets.TryDequeue(out var packet))
            {
                if (packet.GatewayInstanceId == gatewayInstanceId) result.Add(packet);
                else if (_time.GetElapsedTime(packet.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(packet);
                else dropped++;
            }
            foreach (var packet in deferred) _publicPackets.Enqueue(packet);
            ReportDropped("public packet", dropped);
            return result.ToArray();
        }, token);

    // 주인 Gateway가 영구 이탈하면 그 항목은 아무도 가져가지 않는다. 수명이 지난 것은 버려야 큐가 영원히 순환하지 않는다.
    private void ReportDropped(string queue, int count)
    {
        if (count == 0) return;
        _metrics.QueueDropped(queue, count);
        _logger.LogWarning("Field dropped orphaned queue items. Queue={Queue} Count={Count} Total={Total}", queue, count, Interlocked.Add(ref _droppedQueueItems, count));
    }

    private void ReportRejected(string queue)
    {
        _metrics.QueueRejected(queue);
        _logger.LogWarning("Field queue is full. Queue={Queue} Total={Total}", queue, Interlocked.Increment(ref _rejectedQueueItems));
    }

    public Task<bool> PrepareTransferAsync(FieldTransferPrepareRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (request.WorldId != _options.WorldId || !_options.ServedMapIds.Contains(request.TargetMapId) || !Guid.TryParseExact(request.TransferId, "N", out _)) return false;
            if (_world.Players.Count >= _options.MaxCharacters) return false;
            _transferReservations[request.TransferId] = _time.GetUtcNow().AddSeconds(10);
            return true;
        }, token);

    // 쓰이지 않은 예약은 아무도 회수하지 않으므로 정리 주기에 함께 지운다.
    private void RemoveExpiredReservations()
    {
        var now = _time.GetUtcNow();
        foreach (var transferId in _transferReservations.Where(reservation => reservation.Value < now).Select(reservation => reservation.Key).ToArray())
            _transferReservations.Remove(transferId);
    }

    public async Task<FieldJoinResponse> ActivateTransferAsync(FieldTransferCommitRequest transfer, FieldJoinRequest join, CancellationToken token)
    {
        var prepared = await OnLoopAsync(() => _transferReservations.Remove(transfer.TransferId, out var expiry) && expiry >= _time.GetUtcNow(), token);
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
        var expired = await OnLoopAsync(() => { RemoveExpiredReservations(); return _registry.TakeExpired(); }, token);
        foreach (var player in expired)
        {
            await PersistAsync(player, token);
            await _dbWorker.ReleaseAsync(player.CreateSave(), token);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 카탈로그는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        _ = LoadCatalogsAsync(token);
        using var timer = new PeriodicTimer(TickPeriod);
        // 저장 주기는 "몇 시에 저장했는가"라 벽시계로 잡고, 게임 tick은 경과 시간이라 단조 증가 눈금으로 잡는다.
        var nextSave = _time.GetUtcNow().AddSeconds(_options.SaveIntervalSeconds);
        var previousTickStart = 0L;
        while (await timer.WaitForNextTickAsync(token))
        {
            var tickStart = _time.GetTimestamp();
            // 밀린 정도는 "직전 틱 시작부터 이번 틱 시작까지 - 주기"로 잰다.
            // PeriodicTimer는 놓친 틱을 쌓아 두지 않으므로 절대 예정 시각을 따로 유지하면 한 번 밀린 뒤 영원히 어긋난다.
            var delay = previousTickStart == 0 ? TimeSpan.Zero : _time.GetElapsedTime(previousTickStart, tickStart) - TickPeriod;
            previousTickStart = tickStart;
            // 헬스체크가 루프 밖에서 읽는다(M03). 루프가 멈추면 이 값이 늙는 것이 곧 장애 신호다.
            Interlocked.Exchange(ref _lastTickAt, tickStart);
            // 큐 깊이는 비우기 전에 읽어야 실제로 밀려 있던 양이 된다.
            _metrics.RecordWorldState(_world.Players.Count, _commands.Count, _publicPackets.Count);

            var processedCommands = 0;
            while (_commands.TryDequeue(out var command)) { command(); processedCommands++; }
            _world.Tick(_time.GetTimestamp());
            foreach (var player in _world.Players)
            {
                if (player.Transferring || player.Dead || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal)) continue;
                // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
                if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); continue; }
                if (!player.BeginTransfer()) continue;
                _transferRequests.Enqueue((new FieldTransferRequest { TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId, RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = portal.TargetMapId, TargetX = portal.TargetX, TargetY = portal.TargetY }, _time.GetTimestamp()));
            }
            Interlocked.Increment(ref _tick);
            if (_time.GetUtcNow() >= nextSave)
            {
                nextSave = _time.GetUtcNow().AddSeconds(_options.SaveIntervalSeconds);
                foreach (var player in _world.Players)
                    if (player.TryBeginSave(out var save)) _ = PersistInBackgroundAsync(player, save, token);
            }
            // 음수 delay(타이머가 조금 일찍 깬 경우)는 밀린 것이 아니므로 0으로 본다.
            _metrics.RecordTick(_time.GetElapsedTime(tickStart), delay > TimeSpan.Zero ? delay : TimeSpan.Zero, processedCommands);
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

    // 외부 요청은 모두 이 길로 들어온다. 저장 완료 같은 내부 콜백은 여기를 거치지 않으므로 상한과 무관하게 항상 처리된다.
    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_commands.Count >= MaxPendingCommands)
        {
            ReportRejected("command");
            completion.SetException(new InvalidOperationException("Field command queue is full."));
            return completion.Task;
        }
        _commands.Enqueue(() => { try { completion.SetResult(operation()); } catch (Exception exception) { completion.SetException(exception); } });
        return completion.Task.WaitAsync(token);
    }

    private RoutedSnapshot CreateRoutedSnapshot(PlayerState player)
    {
        var snapshot = _world.Snapshot(Interlocked.Read(ref _tick), player.MapId);
        snapshot.RouteEpoch = player.RouteEpoch;
        snapshot.Npcs = _world.NpcsFor(player.MapId);
        return new RoutedSnapshot(player.Admission.SessionId, player.Admission.AdmissionId, player.RouteEpoch, snapshot);
    }

    private void QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets) { ReportRejected("public packet"); return; }
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, packet, _time.GetTimestamp()));
    }

    /// <summary>처치한 NPC 한 마리. 보상 요청에 필요한 정보만 담는다.</summary>
    private sealed record Kill(long NpcId, NpcTypeData Type, long DeathSequence);
}

public sealed record RoutedSnapshot(string SessionId, string AdmissionId, long RouteEpoch, WorldSnapshot Snapshot);
public sealed record RoutedPublicPacket(string GatewayInstanceId, string SessionId, string AdmissionId, long RouteEpoch, byte[] Packet, long EnqueuedAt);
