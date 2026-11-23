using FieldServer.Infrastructure;
using SharedObservability;
using SharedProtocol;
using SharedWorld;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MemoryPack;

namespace FieldServer.World;

/// <summary>
/// Field의 로직 스레드. 월드 상태를 만지는 유일한 스레드라 잠금이 없다.
///
/// 이 스레드는 <see cref="LogicQueue"/>에 들어온 일감(클라이언트 패킷·DB 결과·내부 HTTP 요청)을 들어오는 즉시 처리하고,
/// 50ms마다 한 번 틱(이동·NPC·버프 만료·시야·주기 저장)을 돈다. 할 일이 없을 때만 다음 틱까지 남은 시간만큼 기다린다.
///
/// DB가 필요한 처리는 요청을 DB 스레드(<see cref="DbOperationProcessor"/>)에 맡기고 곧바로 다음 일감으로 넘어간다.
/// DB 스레드가 결과를 큐에 넣으면 이 스레드가 그것을 꺼내 맡겼던 처리를 이어 간다. async/await를 쓰지 않는다.
/// </summary>
public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, AoiPublisher aoi, SkillCatalog skills, StatCatalog stats, NpcTypeCatalog npcTypes, DbOperationProcessor dbWorker, LogicQueue logic, FieldOptions options, TimeProvider time, ILogger<FieldRuntime> logger, FieldMetrics? metrics = null, ServiceDrainState? drain = null, GameLogClient? gameLog = null) : IHostedService, IDisposable, IAoiPacketSink
{
    private static readonly TimeSpan TickPeriod = FieldWorld.TickPeriod;

    // 세션마다 상한이 따로 있으므로(FieldOptions.MaxPendingAoiPacketsPerSession) 이 값은 전체 안전망이다.
    private const int MaxPendingPublicPackets = 16384;
    private const int MaxPendingTransferRequests = 256;
    // 퇴장 하나는 입장 레인에 한 번에 요청 하나만 세운다. 동시에 띄우는 퇴장이 DB 스레드 하나의 칸 수보다 적으면
    // 모두 한 줄로 몰려도 종료 절차 자체가 레인을 채워 거절당하는 일이 없고, 그 사이 들어오는 다른 퇴장에도 자리가 남는다.
    private const int DrainParallelism = DbOperationProcessor.AdmissionCapacityPerWorker / 2;

    /// <summary>경험치를 나눠 받을 수 있는 거리(픽셀). 이보다 멀리 있는 파티원은 몫이 없다.</summary>
    private const float ExpShareRadius = 1200f;

    /// <summary>거래를 걸 수 있는 거리(픽셀). 가까이 있어야 한다는 제약이 거래 세션을 한 Field 안에 묶는다.</summary>
    private const float TradeRadius = 300f;

    /// <summary>결과를 모르는 거래 정산을 같은 CommandId로 보내는 최대 횟수(처음 포함).</summary>
    private const int TradeSettleAttempts = 3;

    /// <summary>
    /// 처치 보상이 실패했을 때 같은 RequestId로 다시 보내는 간격. 합이 약 1분이다 — DBWorker 안의 짧은 재시도(3회)를 넘는 경합·장애를 견딘다.
    /// 그래도 안 되면 요청 내용을 오류 로그에 남기고 포기한다.
    /// </summary>
    private static readonly TimeSpan[] RewardRetryDelays = [.. new[] { 1, 2, 4, 8, 15, 30 }.Select(seconds => TimeSpan.FromSeconds(seconds))];

    /// <summary>퇴장이 보상 재시도를 기다리는 최대 시간. lease를 반납하면 보상이 거절되므로 잠시 기다리지만 퇴장을 오래 붙잡지는 않는다.</summary>
    private static readonly TimeSpan RewardRetryLeaveWait = TimeSpan.FromSeconds(10);

    private readonly AdmissionRegistry _registry = registry;
    private readonly FieldWorld _world = world;
    private readonly AoiPublisher _aoi = aoi;
    private readonly SkillCatalog _skills = skills;
    private readonly StatCatalog _stats = stats;
    private readonly NpcTypeCatalog _npcTypes = npcTypes;
    private readonly DbOperationProcessor _dbWorker = dbWorker;
    private readonly LogicQueue _logic = logic;
    private readonly FieldOptions _options = options;
    private readonly TimeProvider _time = time;
    private readonly ILogger<FieldRuntime> _logger = logger;
    private readonly FieldMetrics _metrics = metrics ?? new FieldMetrics();
    private readonly ServiceDrainState _drain = drain ?? new ServiceDrainState();
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentQueue<(FieldTransferRequest Request, long EnqueuedAt)> _transferRequests = new();
    private readonly ConcurrentQueue<RoutedPublicPacket> _publicPackets = new();
    // 클라이언트 패킷을 만드는 자리. 로직 스레드만 쓰므로 하나를 계속 되쓴다.
    private readonly PacketFrameBuffer _publicFrame = new();
    private readonly Dictionary<string, DateTimeOffset> _transferReservations = [];
    // 진행 중인 거래. 캐릭터 번호 -> 세션. 두 사람이 같은 세션을 가리킨다.
    private readonly Dictionary<long, TradeSession> _trades = [];
    // 첫 시도가 실패해 재시도 중인 처치 보상. RequestId -> 캐릭터. 퇴장이 이것을 보고 반납을 잠시 미룬다.
    private readonly Dictionary<string, long> _rewardRetries = [];
    // 세션마다 아직 Gateway가 가져가지 않은 패킷 수. 밀린 세션의 시야 갱신을 건너뛰는 근거다.
    private readonly Dictionary<string, int> _pendingBySession = [];
    private readonly List<(PlayerState Player, PlayerSave Save)> _dueSaves = [];
    // ViewersAround가 로직 스레드에서 재사용하는 그릇.
    private readonly HashSet<long> _nearbyCharacters = [];
    // 정해진 시각에 할 일(보상·정산 재시도, 표 다시 읽기). 틱마다 시각이 된 것을 꺼낸다.
    private readonly PriorityQueue<Action, long> _scheduled = new();
    // 다음 틱에 다시 볼 일(진행 중인 저장이 끝나길 기다리는 퇴장·전이). 시각이 아니라 틱 수로 센다.
    private List<Action> _nextTick = [];
    private Thread? _thread;
    // Gateway 링크에 "보낼 것이 생겼다"고 알린다. 링크는 가져가기 전에 이 신호를 잡아 두고, 다 보낸 뒤 기다린다.
    private TaskCompletionSource _outboundReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _outboundQueued;
    private long _aoiCycle;
    private long _tick;
    private long _lastTickAt;
    private long _nextCleanupAt;
    private int _commandsSinceTick;
    private long _droppedQueueItems;
    private long _rejectedQueueItems;
    private volatile bool _catalogLoadStarted;
    private volatile bool _npcSpawnsLoaded;
    private long _previousTickStart;

    private TimeSpan DeferredItemLifetime => TimeSpan.FromMilliseconds(_options.DeferredItemLifetimeMs);
    private TimeSpan ReviveWait => TimeSpan.FromSeconds(_options.ReviveWaitSeconds);

    /// <summary>주인 Gateway가 가져가지 않아 수명이 지나 버린 큐 항목 수.</summary>
    public long DroppedQueueItems => Interlocked.Read(ref _droppedQueueItems);

    /// <summary>큐 상한을 넘겨 거절한 항목 수.</summary>
    public long RejectedQueueItems => Interlocked.Read(ref _rejectedQueueItems);

    /// <summary>
    /// 마지막 틱이 시작된 뒤로 지난 시간. 아직 첫 틱을 돌지 않았으면 null이다.
    /// 헬스체크가 로직 스레드의 생사를 이 값 하나로 본다. 눈금은 루프가 쓰는 것과 같은 TimeProvider다.
    /// </summary>
    public TimeSpan? SinceLastTick
    {
        get
        {
            var lastTickAt = Interlocked.Read(ref _lastTickAt);
            return lastTickAt == 0 ? null : _time.GetElapsedTime(lastTickAt);
        }
    }

    public Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse>(done => Join(request, done), token);

    /// <summary>입장. lease를 DB에서 얻은 뒤 월드에 넣는다. 로직 스레드에서만 부른다.</summary>
    private void Join(FieldJoinRequest request, Action<FieldJoinResponse> done)
    {
        // 종료 중이거나 표를 아직 못 읽은 Field는 새 손님을 받지 않는다. 기본 능력치로 캐릭터를 만들면 읽은 뒤에도 그 값이 남는다.
        // Gateway는 Full을 다른 Field로 옮길 근거로 쓴다.
        if (_drain.IsDraining || !CatalogsReady)
        {
            done(new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId });
            return;
        }
        if (_registry.TryGetJoin(request, out var existing)) { done(existing); return; }

        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        _dbWorker.Acquire(request, owner, acquired =>
        {
            if (acquired.Result != 0 || acquired.Data is null)
            {
                done(new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId });
                return;
            }

            var response = _registry.Join(request, acquired.Data);
            if (response.Result != 0)
            {
                var data = acquired.Data;
                _dbWorker.Release(new PlayerSave(request.WorldId, request.CharacterId, owner, data.OwnerEpoch, data.StateVersion, data.MapId, data.PositionX, data.PositionY, data.Hp, data.DeadAtUnixMs, string.Empty),
                    _ => done(response));
                return;
            }

            // 입장 직후 레벨·경험치·골드와 합산된 능력치를 한 번 알려 준다. 클라이언트는 이 값으로 상태창을 채운다.
            if (_world.TryGet(request.AdmissionId, out var player)) QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            done(response);
        });
    }

    /// <summary>
    /// 이동 입력을 로직 큐에 넣고 바로 돌아온다. 이동 입력에는 돌려줄 답이 없으므로 수신 루프가 기다릴 이유가 없다.
    ///
    /// 검증(주인 Gateway·세션·route epoch)은 일감 안에서 로직 스레드가 한다.
    /// 시각은 받은 순간의 것을 그대로 들고 들어간다 — 입력 빈도 제한이 처리 시각이 아니라
    /// 도착 시각으로 판정되어야 하기 때문이다.
    /// </summary>
    public void QueueMove(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input)
    {
        var timestamp = _time.GetTimestamp();
        TryPost(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return;
            _world.ApplyMove(admissionId, input, timestamp);
        });
    }

    /// <summary>
    /// 이동이 아닌 클라이언트 패킷을 로직 큐에 넣고 바로 돌아온다. 처리는 로직 스레드가 들어오는 즉시 한다.
    /// 한 플레이어의 패킷은 들어온 순서대로 처리된다 — 큐가 하나이고 꺼내는 스레드도 하나다.
    /// </summary>
    public void QueueClientPacket(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, byte[] publicPacket)
    {
        if (publicPacket.Length < PacketHeader.Size || publicPacket.Length > PacketHeader.MaxFrameSize) return;
        TryPost(() => HandleClientPacket(gatewayInstanceId, sessionId, admissionId, routeEpoch, publicPacket));
    }

    private void HandleClientPacket(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, byte[] publicPacket)
    {
        if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
            || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return;

        switch ((PacketId)PacketHeader.ReadId(publicPacket))
        {
            case PacketId.EquipmentInventoryRequest:
                QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
                return;

            case PacketId.SkillListRequest:
                QueueSkillList(player);
                return;

            case PacketId.UseSkillRequest:
                var useSkill = MemoryPackSerializer.Deserialize<UseSkillRequest>(publicPacket);
                if (useSkill is not null) UseSkill(admissionId, player, useSkill);
                return;

            case PacketId.AttackNpcRequest:
                var attack = MemoryPackSerializer.Deserialize<AttackNpcRequest>(publicPacket);
                if (attack is not null) AttackNpc(admissionId, player, attack.NpcId);
                return;

            case PacketId.ReviveRequest:
                Revive(player);
                return;

            case PacketId.DiscardItemRequest:
                var discard = MemoryPackSerializer.Deserialize<DiscardItemRequest>(publicPacket);
                if (discard is not null) DiscardItem(admissionId, player, discard, routeEpoch);
                return;

            case PacketId.ChangeEquipmentRequest:
                var change = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(publicPacket);
                if (change is not null) ChangeEquipment(admissionId, player, change, routeEpoch);
                return;

            case PacketId.ShopCommandRequest:
                var shop = MemoryPackSerializer.Deserialize<ShopCommandRequest>(publicPacket);
                if (shop is not null) Shop(admissionId, player, shop);
                return;

            case PacketId.MailListRequest:
                MailList(admissionId, player);
                return;

            case PacketId.MailClaimRequest:
                var claim = MemoryPackSerializer.Deserialize<MailClaimRequest>(publicPacket);
                if (claim is not null) MailClaim(admissionId, player, claim);
                return;

            case PacketId.QuestCommandRequest:
                var quest = MemoryPackSerializer.Deserialize<QuestCommandRequest>(publicPacket);
                if (quest is not null) Quest(admissionId, player, quest);
                return;

            case PacketId.TradeCommandRequest:
                var trade = MemoryPackSerializer.Deserialize<TradeCommandRequest>(publicPacket);
                if (trade is not null) Trade(admissionId, player, trade);
                return;

            case PacketId.ChannelChangeRequest:
                var channel = MemoryPackSerializer.Deserialize<ChannelChangeRequest>(publicPacket);
                if (channel is not null) ChangeChannel(player, channel.ChannelId);
                return;

            default:
                return;
        }
    }

    /// <summary>DB 결과가 돌아왔을 때 그 사이 퇴장·재입장으로 다른 사람이 되지 않았는지 본다.</summary>
    private bool IsCurrent(string admissionId, PlayerState player) => _world.TryGet(admissionId, out var current) && current == player;

    /// <summary>
    /// 같은 맵의 다른 채널로 옮긴다. 포털과 똑같은 전이 절차를 타되 도착지 맵이 지금 맵이다.
    ///
    /// 이 요청이 Field 로 오는 이유는 <b>지금 서 있는 자리</b> 때문이다. 채널을 바꿔도 사람은 그 자리에
    /// 그대로 있어야 하는데, 그 좌표를 아는 것은 월드를 들고 있는 이 프로세스뿐이다. Gateway 가 시작하면
    /// 스폰 지점으로 되돌리는 수밖에 없다.
    ///
    /// 어느 채널이 떠 있는지는 여기서 보지 않는다 — 등록소를 읽는 것은 Gateway 다. 여기서는 "옮길 수 있는
    /// 상태인가"만 보고, 없는 채널은 Gateway 가 거절한다.
    /// </summary>
    private void ChangeChannel(PlayerState player, int targetChannelId)
    {
        var result = ChannelChangeResult.None;
        if (MapCatalog.IsInstanced(player.MapId)) result = ChannelChangeResult.NotAllowedHere;
        else if (targetChannelId <= 0 || targetChannelId == _options.ChannelId) result = ChannelChangeResult.InvalidRequest;
        else if (player.Dead || player.Transferring) result = ChannelChangeResult.Busy;
        else if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); result = ChannelChangeResult.Failed; }
        else if (!player.BeginTransfer()) result = ChannelChangeResult.Busy;

        if (result != ChannelChangeResult.None)
        {
            QueuePublic(player, new ChannelChangeResponse { Result = (short)result, ChannelId = _options.ChannelId }, PacketId.ChannelChangeResponse);
            return;
        }

        QueueTransfer(new FieldTransferRequest
        {
            TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId,
            RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = player.MapId,
            TargetX = player.X, TargetY = player.Y, TargetChannelId = targetChannelId,
        });
    }

    // ---- 전투 --------------------------------------------------------------------
    // 피해 계산과 NPC HP는 모두 이 프로세스 안에 있다. 공격 한 번에 서버 간 왕복이 없다.

    private void AttackNpc(string admissionId, PlayerState player, long npcId)
    {
        if (player.Dead || player.Transferring) return;
        var now = _time.GetTimestamp();
        // 쿨다운·대상·사거리에서 걸린 공격을 세어 둔다. 정상 클라이언트는 이런 요청을 거의 보내지 않는다.
        if (!player.AttackReady(now)) { player.Anomalies.RecordRejectedAttack(now); return; }
        if (!_world.TryGetNpc(npcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) { player.Anomalies.RecordRejectedAttack(now); return; }
        var dx = npc.X - player.X;
        var dy = npc.Y - player.Y;
        if (dx * dx + dy * dy > player.AttackRange * player.AttackRange) { player.Anomalies.RecordRejectedAttack(now); return; }

        player.StartAttackCooldown(now);
        var kill = Strike(player, npc, player.Attack, now);
        if (kill is not null) GrantKillReward(admissionId, player, kill);
    }

    /// <summary>로직 스레드에서만 호출한다. NPC에 피해를 넣고, 살아 있으면 반격을 받는다. 처치했으면 처치 정보를 돌려준다.</summary>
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

    // 사망은 같은 맵 전체에 알리고 즉시 저장한다. 저장이 늦으면 "죽자마자 재접속"으로 사망을 지울 수 있다.
    private void OnPlayerDied(PlayerState player, long killerNpcId)
    {
        foreach (var viewer in ViewersOf(player))
            QueuePublic(viewer, new PlayerDied { CharacterId = player.Admission.CharacterId, KillerNpcId = killerNpcId, ReviveWaitMs = (int)ReviveWait.TotalMilliseconds }, PacketId.PlayerDied);
        _logger.LogInformation("Player died. Character={CharacterId} Npc={NpcId}", player.Admission.CharacterId, killerNpcId);
        gameLog?.Enqueue(GameEventType.Death, player.Admission.AccountId, player.Admission.CharacterId, killerNpcId);
        player.RequestUrgentSave();
        if (player.TryBeginSave(out var save)) Persist(player, save, DbLane.Save);
    }

    /// <summary>
    /// 처치 보상은 DBWorker에 한 트랜잭션으로 요청한다. RequestId는 처치마다 하나로 정해지므로
    /// 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다.
    /// </summary>
    private void GrantKillReward(string admissionId, PlayerState player, Kill kill)
    {
        var drops = _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared);
        var request = new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence,
                player.Admission.CharacterId, player.OwnerEpoch),
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            NpcTypeId = kill.Type.NpcTypeId,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            ItemCodes = [.. drops],
            PartyMemberIds = ExpShareTargets(player),
        };

        // 요청은 한 번만 만든다. 굴린 드롭·파티 구성이 바뀌면 같은 RequestId의 내용이 달라져 영수증이 충돌로 거절한다.
        _dbWorker.Reward(request, reward => OnKillReward(admissionId, player, kill, request, reward, retries: 0));
    }

    /// <summary>
    /// 처치 보상의 결과. 결과를 모르는 실패면 같은 RequestId로 간격을 늘리며 다시 보낸다 — 영수증이 있으므로 첫 시도가 사실은 반영됐어도
    /// 두 번 들어가지 않는다. 재시도하는 동안은 <see cref="_rewardRetries"/>에 올려 두어 퇴장이 lease 반납을 잠시 미루게 한다.
    /// 반납한 뒤에는 보상이 소유권 불일치로 영영 거절되기 때문이다.
    /// </summary>
    private void OnKillReward(string admissionId, PlayerState player, Kill kill, CombatRewardRequest request, CharacterServiceResponse<CombatRewardData> reward, int retries)
    {
        if (reward.Result == 0 && reward.Data is not null)
        {
            _rewardRetries.Remove(request.RequestId);
            ApplyKillReward(admissionId, player, kill, reward.Data);
            return;
        }

        var lostReason = !IsOutcomeUnknown(reward.Result) ? reward.Result.ToString()
            : retries >= RewardRetryDelays.Length ? "retries exhausted" : null;
        if (lostReason is not null)
        {
            _rewardRetries.Remove(request.RequestId);
            LogRewardLost(request, lostReason);
            return;
        }

        _rewardRetries[request.RequestId] = request.CharacterId;
        Schedule(RewardRetryDelays[retries], () =>
        {
            _metrics.RewardRetried();
            _dbWorker.Reward(request, retried => OnKillReward(admissionId, player, kill, request, retried, retries + 1));
        });
    }

    // DBWorker가 결과를 정해 주지 못한 실패다(DB 오류·경합 소진·큐 가득). 반영됐을 수도 아닐 수도 있으니 같은 RequestId로 다시 보내면 된다.
    // 그 밖의 실패(소유권 상실·잘못된 요청·키 충돌)는 다시 보내도 같다.
    private static bool IsOutcomeUnknown(int result)
        => result is (int)CharacterServiceResult.DatabaseFailure or (int)CharacterServiceResult.Overloaded;

    /// <summary>
    /// 보상을 끝내 못 넣었다. 운영자가 우편으로 보상할 수 있도록 요청 내용 전체를 오류 로그와 지표로 남긴다.
    /// 조용히 사라지는 보상이 없게 하는 것이 목적이다.
    /// </summary>
    private void LogRewardLost(CombatRewardRequest request, string reason)
    {
        _metrics.RewardLost();
        _logger.LogError(
            "Kill reward lost. Reason={Reason} RequestId={RequestId} Character={CharacterId} Npc={NpcTypeId} Exp={Exp} Gold={Gold} Items={Items} PartyMembers={PartyMembers}",
            reason, request.RequestId, request.CharacterId, request.NpcTypeId, request.Exp, request.Gold,
            string.Join(',', request.ItemCodes), string.Join(',', request.PartyMemberIds));
    }

    private void ApplyKillReward(string admissionId, PlayerState player, Kill kill, CombatRewardData rewardData)
    {
        // NPC 종류는 Field만 안다. DBWorker는 자기가 확실히 아는 것(레벨업·아이템·재화)만 남긴다.
        gameLog?.Enqueue(GameEventType.NpcKill, player.Admission.AccountId, player.Admission.CharacterId,
            kill.Type.NpcTypeId, kill.Type.ExpReward, kill.Type.GoldReward);
        // 아이템이 실제로 들어갔을 때만 인벤토리를 다시 읽는다. 경험치·골드만 얻은 처치는 DB 왕복이 한 번뿐이다.
        ReloadEquipmentIf(rewardData.GrantedItemCodes.Count > 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player)) return;
            player.Anomalies.RecordKill(_time.GetTimestamp());
            player.ApplyReward(rewardData);
            ShowReloadedEquipment(player, equipment);

            foreach (var viewer in ViewersOfNpc(kill.NpcId, player))
            {
                QueuePublic(viewer, new NpcKilled
                {
                    NpcId = kill.NpcId,
                    KillerCharacterId = player.Admission.CharacterId,
                    Exp = kill.Type.ExpReward,
                    Gold = kill.Type.GoldReward,
                    ItemCodes = [.. rewardData.GrantedItemCodes],
                    InventoryFull = rewardData.InventoryFull,
                    RespawnMs = kill.Type.RespawnMs,
                }, PacketId.NpcKilled);
            }

            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            // 레벨업으로 스킬을 배웠으면 새 목록을 그 자리에서 보낸다. 클라이언트가 다시 물어볼 필요가 없다.
            if (rewardData.LeveledUp) QueueSkillList(player);
            ApplyPartyRewards(rewardData.PartyRewards);
        });
    }

    /// <summary>
    /// 경험치를 나눌 파티원을 고른다. 로직 스레드에서만 부른다.
    ///
    /// <b>같은 Field·같은 맵·사거리 안·살아 있음</b>이 조건이다. 이 제약이 있어야 나눠 준 결과를
    /// 그 자리에서 메모리에 반영하고 각자에게 알릴 수 있다. 조건을 풀면 다른 Field가 들고 있는
    /// 캐릭터의 레벨을 DB에서만 바꾸게 되고, 그쪽 메모리는 낡은 레벨로 계속 싸운다.
    /// </summary>
    internal List<long> ExpShareTargets(PlayerState player)
    {
        if (player.PartyMemberIds.Count == 0) return [];
        var targets = new List<long>();
        foreach (var memberId in player.PartyMemberIds)
        {
            if (memberId == player.Admission.CharacterId) continue;
            if (!_world.TryGetByCharacter(memberId, out var member) || member.Dead || member.MapId != player.MapId) continue;
            var dx = member.X - player.X;
            var dy = member.Y - player.Y;
            if (dx * dx + dy * dy > ExpShareRadius * ExpShareRadius) continue;
            targets.Add(memberId);
        }

        return targets;
    }

    /// <summary>DB에 반영된 파티원 몫을 메모리에도 반영하고 각자에게 알린다. 로직 스레드에서만 부른다.</summary>
    internal void ApplyPartyRewards(IReadOnlyList<PartyRewardData> rewards)
    {
        foreach (var reward in rewards)
        {
            if (!_world.TryGetByCharacter(reward.CharacterId, out var member)) continue;
            member.ApplyReward(new CombatRewardData
            {
                Level = reward.Level, Exp = reward.Exp, NeedExp = reward.NeedExp,
                Gold = member.Gold, LearnedSkillIds = reward.LearnedSkillIds,
            });
            QueuePublic(member, member.Progress(), PacketId.CharacterProgress);
            if (reward.LeveledUp) QueueSkillList(member);
        }
    }

    /// <summary>처치 하나를 가리키는 32자리 멱등 키. 같은 writer lease 안의 같은 NPC 죽음이면 재시도해도 같은 값이다.</summary>
    public static string KillRequestId(int worldId, long npcId, long deathSequence)
        => KillRequestId(worldId, npcId, deathSequence, 0, 0);

    public static string KillRequestId(int worldId, long npcId, long deathSequence, long characterId, long ownerEpoch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kill:{worldId}:{npcId}:{deathSequence}:{characterId}:{ownerEpoch}")).AsSpan(0, 16)).ToLowerInvariant();

    // ---- 사망과 부활 ------------------------------------------------------------------

    private void Revive(PlayerState player)
    {
        var result = !player.Dead ? ReviveResult.NotDead
            : !player.ReviveReady(ReviveWait, _time.GetUtcNow().ToUnixTimeMilliseconds()) ? ReviveResult.TooEarly
            : ReviveResult.None;
        if (result != ReviveResult.None)
        {
            QueuePublic(player, new PlayerRevived { Result = (short)result, CharacterId = player.Admission.CharacterId, Hp = player.Hp, X = player.X, Y = player.Y }, PacketId.PlayerRevived);
            return;
        }

        var (x, y) = SpawnOf(player.MapId);
        player.Revive(x, y);
        _world.Reposition(player);
        foreach (var viewer in ViewersOf(player))
            QueuePublic(viewer, new PlayerRevived { Result = (short)ReviveResult.None, CharacterId = player.Admission.CharacterId, Hp = player.Hp, X = player.X, Y = player.Y }, PacketId.PlayerRevived);
        QueuePublic(player, player.Progress(), PacketId.CharacterProgress);

        // 부활도 사망과 같이 즉시 저장한다. 그러지 않으면 부활 직후 프로세스가 죽었을 때 다시 시체가 된다.
        player.RequestUrgentSave();
        if (player.TryBeginSave(out var save)) Persist(player, save, DbLane.Save);
    }

    /// <summary>
    /// 이 사건을 볼 사람들. AOI가 들어오면서 "같은 맵 전원"이 아니라 "이 캐릭터가 시야에 들어 있는 세션"이 된다.
    /// 시전자 자신은 시야 계산과 무관하게 항상 받는다 — 자기 행동의 결과는 화면 밖에서도 알아야 한다.
    /// </summary>
    private List<PlayerState> ViewersOf(PlayerState actor)
        => ViewersAround(actor, actor.MapId, actor.X, actor.Y, viewer => viewer.Vision.Players.ContainsKey(actor.Admission.CharacterId));

    private List<PlayerState> ViewersOfNpc(long npcId, PlayerState actor)
    {
        var (x, y) = _world.TryGetNpc(npcId, out var npc) ? (npc.X, npc.Y) : (actor.X, actor.Y);
        return ViewersAround(actor, actor.MapId, x, y, viewer => viewer.Vision.Npcs.ContainsKey(npcId));
    }

    /// <summary>
    /// 맵 전원을 훑지 않고 격자에서 근처 후보만 꺼내 시야 기억으로 거른다. 사건 하나에 맵 인원만큼 도는 비용을 없앤다.
    /// 시야 기억은 마지막 시야 주기 기준이라 그 사이 섹터를 넘었을 수 있으므로, 시야 반경보다 한 칸 넓게 본다.
    /// </summary>
    private List<PlayerState> ViewersAround(PlayerState actor, int mapId, float x, float y, Func<PlayerState, bool> sees)
    {
        _world.CollectPlayersNear(mapId, x, y, _options.AoiRadius + 1, _nearbyCharacters);
        var viewers = new List<PlayerState> { actor };
        foreach (var characterId in _nearbyCharacters)
            if (characterId != actor.Admission.CharacterId && _world.TryGetByCharacter(characterId, out var viewer) && sees(viewer)) viewers.Add(viewer);
        return viewers;
    }

    private (float X, float Y) SpawnOf(int mapId)
        => mapId == _options.MapId || !MapCatalog.TryGet(mapId, out var map) ? (_options.SpawnX, _options.SpawnY) : (map.SpawnX, map.SpawnY);

    // ---- 인벤토리 ---------------------------------------------------------------------

    private void DiscardItem(string admissionId, PlayerState player, DiscardItemRequest request, long routeEpoch)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.CharacterItemId <= 0)
        {
            QueuePublic(player, new DiscardItemResponse { Result = (short)CharacterServiceResult.InvalidRequest, CommandId = request.CommandId, State = player.Equipment }, PacketId.DiscardItemResponse);
            return;
        }

        _dbWorker.DiscardItem(new ItemDiscardRequest
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            CharacterItemId = request.CharacterItemId,
        }, result => ReloadEquipmentIf(result.Result == 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player) || player.RouteEpoch != routeEpoch) return;
            if (equipment is { Result: 0, Data: not null }) player.ChangeEquipment(equipment.Data);
            QueuePublic(player, new DiscardItemResponse { Result = (short)result.Result, CommandId = request.CommandId, State = player.Equipment }, PacketId.DiscardItemResponse);
        }));
    }

    /// <summary>
    /// 바뀌었을 때만 인벤토리를 DB에서 다시 읽고, 결과를 들고 <paramref name="next"/>로 이어 간다. 읽지 않았으면 null을 넘긴다.
    /// 실패한 요청까지 다시 읽으면 DB 왕복이 두 배가 된다.
    /// </summary>
    private void ReloadEquipmentIf(bool changed, PlayerState player, Action<CharacterServiceResponse<EquipmentStateData>?> next)
    {
        if (changed) _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment => next(equipment));
        else next(null);
    }

    /// <summary>다시 읽은 인벤토리를 메모리에 반영하고 클라이언트에 보낸다. 읽지 못했으면 그대로 둔다(추측해서 고치지 않는다).</summary>
    private void ShowReloadedEquipment(PlayerState player, CharacterServiceResponse<EquipmentStateData>? equipment)
    {
        if (equipment is not { Result: 0, Data: not null }) return;
        player.ChangeEquipment(equipment.Data);
        QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
    }

    // ---- 상점·우편·퀘스트·거래 -----------------------------------------------------
    //
    // 이 요청들이 Gateway가 아니라 Field를 지나는 이유는 하나다 — 캐릭터의 골드와 인벤토리를 건드리고,
    // 그 writer lease를 쥐고 있는 곳이 Field이기 때문이다. Field만 OwnerId·OwnerEpoch를 안다.
    // 반대로 친구·길드·랭킹처럼 소유 상태를 건드리지 않는 것은 Gateway가 DBWorker에 바로 묻는다.

    private static bool CanUseService(PlayerState player, int serviceId, bool quests)
        => !player.Dead && !player.Transferring && MapCatalog.TryGet(player.MapId, out var map)
            && map.Services.Any(service => service.Id == serviceId && service.GivesQuests == quests && service.InRange(player.X, player.Y));

    private void Shop(string admissionId, PlayerState player, ShopCommandRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((ShopCommand)request.Command) || request.Quantity is < 1 or > 100
            || !CanUseService(player, request.ServiceId, false))
        {
            QueuePublic(player, new ShopCommandResponse { Result = (short)EconomyResult.InvalidRequest, CommandId = request.CommandId, Command = request.Command, ServiceId = request.ServiceId }, PacketId.ShopCommandResponse);
            return;
        }

        var changesInventory = (ShopCommand)request.Command != ShopCommand.List;
        _dbWorker.Shop(new ShopCommandRequestData
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            Command = request.Command,
            ItemCode = request.ItemCode,
            CharacterItemId = request.CharacterItemId,
            Quantity = request.Quantity,
            ServiceId = request.ServiceId,
        }, result => ReloadEquipmentIf(result.Result == 0 && changesInventory, player, equipment =>
        {
            if (!IsCurrent(admissionId, player)) return;
            if (result.Result == 0 && result.Data is not null && changesInventory) player.SetGold(result.Data.Gold);
            ShowReloadedEquipment(player, equipment);
            QueuePublic(player, new ShopCommandResponse
            {
                Result = (short)result.Result, CommandId = request.CommandId, Gold = player.Gold,
                Command = request.Command, ServiceId = request.ServiceId, Entries = result.Data?.Entries ?? [],
            }, PacketId.ShopCommandResponse);
            if (result.Result == 0) QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
        }));
    }

    private void MailList(string admissionId, PlayerState player)
        => _dbWorker.MailList(new MailListRequestData { WorldId = _options.WorldId, CharacterId = player.Admission.CharacterId }, result =>
        {
            if (!IsCurrent(admissionId, player)) return;
            QueuePublic(player, new MailListResponse
            {
                Result = (short)result.Result,
                Mails = result.Data is null ? [] : [.. result.Data.Mails.Select(mail => new MailEntry
                {
                    MailId = mail.MailId, SenderName = mail.SenderName, Title = mail.Title, Body = mail.Body,
                    ItemCode = mail.ItemCode, ItemQuantity = mail.ItemQuantity, Gold = mail.Gold,
                    SentAtUnixMs = mail.SentAtUnixMs, ExpiresAtUnixMs = mail.ExpiresAtUnixMs,
                })],
            }, PacketId.MailListResponse);
        });

    private void MailClaim(string admissionId, PlayerState player, MailClaimRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.MailId <= 0)
        {
            QueuePublic(player, new MailClaimResponse { Result = (short)EconomyResult.InvalidRequest, CommandId = request.CommandId, MailId = request.MailId }, PacketId.MailClaimResponse);
            return;
        }

        _dbWorker.MailClaim(new MailClaimRequestData
        {
            WorldId = _options.WorldId, CommandId = request.CommandId, CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId, OwnerEpoch = player.OwnerEpoch, MailId = request.MailId,
        }, result => ReloadEquipmentIf(result.Result == 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player)) return;
            if (result.Result == 0 && result.Data is not null) player.SetGold(result.Data.Gold);
            ShowReloadedEquipment(player, equipment);
            QueuePublic(player, new MailClaimResponse
            {
                Result = (short)result.Result, CommandId = request.CommandId, MailId = request.MailId, Gold = player.Gold,
            }, PacketId.MailClaimResponse);
            if (result.Result == 0) QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
        }));
    }

    private void Quest(string admissionId, PlayerState player, QuestCommandRequest request)
    {
        if (!Enum.IsDefined((QuestCommand)request.Command))
        {
            QueuePublic(player, new QuestCommandResponse { Result = (short)QuestResult.InvalidRequest, CommandId = request.CommandId }, PacketId.QuestCommandResponse);
            return;
        }

        if ((QuestCommand)request.Command == QuestCommand.List)
        {
            _dbWorker.QuestList(new QuestListRequestData { WorldId = _options.WorldId, CharacterId = player.Admission.CharacterId }, list =>
            {
                if (IsCurrent(admissionId, player)) QueuePublic(player, BuildQuestList(list), PacketId.QuestListResponse);
            });
            return;
        }

        if (!CanUseService(player, request.ServiceId, true))
        {
            QueuePublic(player, new QuestCommandResponse { Result = (short)QuestResult.InvalidRequest, CommandId = request.CommandId }, PacketId.QuestCommandResponse);
            return;
        }

        var command = new QuestCommandRequestData
        {
            WorldId = _options.WorldId, CommandId = request.CommandId, CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId, OwnerEpoch = player.OwnerEpoch, Command = request.Command, QuestId = request.QuestId,
        };
        Action<CharacterServiceResponse<QuestCommandResultData>> finish = result =>
        {
            // 완료 보상은 경험치·골드·아이템을 함께 준다. 바뀐 것을 그 자리에서 다시 읽어 보낸다.
            var rewarded = result.Result == 0 && (QuestCommand)request.Command == QuestCommand.Complete;
            ReloadEquipmentIf(rewarded && result.Data?.RewardItemCode > 0, player, equipment =>
            {
                if (!IsCurrent(admissionId, player)) return;
                if (rewarded && result.Data is not null)
                {
                    player.ApplyReward(new CombatRewardData { Level = result.Data.Level, Exp = result.Data.Exp, Gold = result.Data.Gold, LearnedSkillIds = result.Data.LearnedSkillIds });
                    QueueSkillList(player);
                    ShowReloadedEquipment(player, equipment);
                    QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
                }

                QueuePublic(player, new QuestCommandResponse
                {
                    Result = (short)result.Result, CommandId = request.CommandId, QuestId = request.QuestId,
                    Status = result.Data?.Status ?? 0, Progress = result.Data?.Progress ?? 0,
                }, PacketId.QuestCommandResponse);
            });
        };
        if ((QuestCommand)request.Command == QuestCommand.Accept) _dbWorker.QuestAccept(command, finish);
        else _dbWorker.QuestComplete(command, finish);
    }

    private static QuestListResponse BuildQuestList(CharacterServiceResponse<QuestListData> list)
    {
        if (list.Result != 0 || list.Data is null) return new QuestListResponse { Result = (short)list.Result };
        var progress = list.Data.Progress.ToDictionary(entry => entry.QuestId);
        return new QuestListResponse
        {
            Result = 0,
            Quests = [.. list.Data.Quests.Select(quest => new QuestEntry
            {
                QuestId = quest.QuestId, Name = quest.Name, TargetId = quest.TargetId, TargetCount = quest.TargetCount,
                RequiredLevel = quest.RequiredLevel, RewardExp = quest.RewardExp, RewardGold = quest.RewardGold,
                RewardItemCode = quest.RewardItemCode, RewardItemName = quest.RewardItemName,
                RewardItemType = quest.RewardItemType, RewardItemImage = quest.RewardItemImage,
                Progress = progress.TryGetValue(quest.QuestId, out var current) ? current.Progress : 0,
                // -1 은 "아직 수락하지 않음"이다. 진행도 행이 없다는 것과 같은 뜻이다.
                Status = progress.TryGetValue(quest.QuestId, out var status) ? status.Status : -1,
            })],
        };
    }

    /// <summary>
    /// 거래. 세션은 이 프로세스 메모리에 있고, 성사만 DBWorker의 한 트랜잭션이 한다.
    /// 로직 스레드에서 상태를 바꾸므로 잠금이 없다.
    /// </summary>
    private void Trade(string admissionId, PlayerState player, TradeCommandRequest request)
    {
        if (!Enum.IsDefined((TradeCommand)request.Command)) return;
        var session = ApplyTradeCommand(admissionId, player, request);
        if (session is not null) SettleTrade(session, BuildSettleRequest(session), attempt: 1);
    }

    /// <summary>정산 요청을 만든다. 두 사람의 writer lease(주인·epoch)가 실려야 DBWorker가 낡은 Field의 정산을 거절한다. 로직 스레드에서만 부른다.</summary>
    private TradeSettleRequestData BuildSettleRequest(TradeSession session)
    {
        _world.TryGetByCharacter(session.LeftCharacterId, out var left);
        _world.TryGetByCharacter(session.RightCharacterId, out var right);
        return session.ToSettleRequest(_options.WorldId, left, right);
    }

    /// <summary>
    /// 정산을 DB 스레드에 맡긴다. 결과를 모를 때(<see cref="EconomyResult.Unavailable"/>: 응답 유실·시간 초과·DB 경합)는 <b>같은 CommandId로</b> 다시 보낸다 —
    /// CommandId가 거래 세션마다 정해지므로 첫 시도가 사실은 반영됐어도 영수증이 같은 결과를 돌려줘 두 번 정산되지 않는다.
    /// 세션은 <see cref="TradeSession.Settling"/> 이라 그동안 들어오는 확정은 거절된다.
    /// </summary>
    private void SettleTrade(TradeSession session, TradeSettleRequestData request, int attempt)
        => _dbWorker.TradeSettle(request, result =>
        {
            if (result.Result == (int)EconomyResult.Unavailable && attempt < TradeSettleAttempts)
            {
                Schedule(TimeSpan.FromMilliseconds(200 * attempt), () => SettleTrade(session, request, attempt + 1));
                return;
            }

            // 결과가 성공이든 실패든 불확실하든, 골드와 가방은 DB에서 다시 읽어 맞춘다. Field의 값은 캐시일 뿐이고
            // 오간 만큼 더하고 빼는 계산은 정산이 실패했거나 응답이 유실됐을 때 DB와 어긋난다.
            _dbWorker.LoadEquipment(_options.WorldId, session.LeftCharacterId, left =>
                _dbWorker.LoadEquipment(_options.WorldId, session.RightCharacterId, right =>
                {
                    _trades.Remove(session.LeftCharacterId);
                    _trades.Remove(session.RightCharacterId);
                    RefreshTraded(session.LeftCharacterId, left);
                    RefreshTraded(session.RightCharacterId, right);
                    NotifyTrade(session, (EconomyResult)result.Result, closed: true);
                    _logger.LogInformation("Trade finished. Left={Left} Right={Right} Result={Result}",
                        session.LeftCharacterId, session.RightCharacterId, result.Result);
                }));
        });

    // 로직 스레드에서만 호출한다. 성사시켜야 하면 그 세션을 돌려준다.
    private TradeSession? ApplyTradeCommand(string admissionId, PlayerState player, TradeCommandRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player) return null;
        var characterId = player.Admission.CharacterId;
        var command = (TradeCommand)request.Command;

        if (command == TradeCommand.Request)
        {
            if (_trades.ContainsKey(characterId)) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
            var partner = _world.Players.FirstOrDefault(other => other.Admission.NickName == request.Target);
            if (partner is null || partner == player || partner.MapId != player.MapId) { QueueTradeError(player, EconomyResult.NotFound); return null; }
            if (_trades.ContainsKey(partner.Admission.CharacterId)) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
            var dx = partner.X - player.X;
            var dy = partner.Y - player.Y;
            if (dx * dx + dy * dy > TradeRadius * TradeRadius) { QueueTradeError(player, EconomyResult.NotFound); return null; }

            var session = new TradeSession
            {
                TradeId = Guid.NewGuid().ToString("N"),
                LeftCharacterId = characterId,
                RightCharacterId = partner.Admission.CharacterId,
            };
            _trades[characterId] = session;
            _trades[partner.Admission.CharacterId] = session;
            NotifyTrade(session, EconomyResult.None, closed: false);
            return null;
        }

        if (!_trades.TryGetValue(characterId, out var trade)) { QueueTradeError(player, EconomyResult.NotFound); return null; }
        if (trade.Settling) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }

        switch (command)
        {
            case TradeCommand.Accept:
                // 신청한 쪽이 스스로 수락할 수는 없다.
                if (characterId == trade.LeftCharacterId) { QueueTradeError(player, EconomyResult.InvalidRequest); return null; }
                trade.Accepted = true;
                break;
            case TradeCommand.Offer:
                if (!trade.Accepted) { QueueTradeError(player, EconomyResult.NotConfirmed); return null; }
                if (request.Gold < 0) { QueueTradeError(player, EconomyResult.InvalidRequest); return null; }
                trade.Offer(characterId, request.CharacterItemId, request.Gold);
                break;
            case TradeCommand.Confirm:
                if (!trade.Accepted) { QueueTradeError(player, EconomyResult.NotConfirmed); return null; }
                trade.Confirm(characterId);
                break;
            case TradeCommand.Cancel:
                _trades.Remove(trade.LeftCharacterId);
                _trades.Remove(trade.RightCharacterId);
                NotifyTrade(trade, EconomyResult.None, closed: true);
                return null;
        }

        NotifyTrade(trade, EconomyResult.None, closed: false);
        if (!trade.BothConfirmed) return null;
        trade.Settling = true;
        return trade;
    }

    private void NotifyTrade(TradeSession trade, EconomyResult result, bool closed)
    {
        foreach (var characterId in new[] { trade.LeftCharacterId, trade.RightCharacterId })
        {
            if (!_world.TryGetByCharacter(characterId, out var member)) continue;
            var partnerName = _world.TryGetByCharacter(trade.PartnerOf(characterId), out var partner) ? partner.Admission.NickName : string.Empty;
            QueuePublic(member, trade.ViewFor(characterId, partnerName, result, closed), PacketId.TradeStateNotice);
        }
    }

    /// <summary>이 캐릭터가 끼어 있던 거래를 깬다. 로직 스레드에서만 부른다.</summary>
    private void CancelTrade(long characterId)
    {
        if (!_trades.TryGetValue(characterId, out var trade)) return;
        _trades.Remove(trade.LeftCharacterId);
        _trades.Remove(trade.RightCharacterId);
        NotifyTrade(trade, EconomyResult.Unavailable, closed: true);
    }

    private void QueueTradeError(PlayerState player, EconomyResult result)
        => QueuePublic(player, new TradeStateNotice { Result = (short)result, Closed = true }, PacketId.TradeStateNotice);

    // 거래가 끝난 두 사람의 메모리 상태를 DB에서 읽은 값으로 다시 맞춘다. 읽지 못했으면 그대로 둔다(추측해서 고치지 않는다).
    private void RefreshTraded(long characterId, CharacterServiceResponse<EquipmentStateData> equipment)
    {
        if (!_world.TryGetByCharacter(characterId, out var member)) return;
        ShowReloadedEquipment(member, equipment);
        QueuePublic(member, member.Progress(), PacketId.CharacterProgress);
    }

    private void ChangeEquipment(string admissionId, PlayerState player, ChangeEquipmentRequest request, long routeEpoch)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((EquipmentSlotCode)request.Slot))
        {
            QueuePublic(player, new ChangeEquipmentResponse
            {
                Result = (short)CharacterServiceResult.InvalidRequest,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.ChangeEquipmentResponse);
            return;
        }

        _dbWorker.ChangeEquipment(player.CreateEquipmentSave(request), result =>
        {
            if (!IsCurrent(admissionId, player) || player.RouteEpoch != routeEpoch) return;
            if (result.Result == 0 && result.Data is not null) player.ChangeEquipment(result.Data);
            QueuePublic(player, new ChangeEquipmentResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.ChangeEquipmentResponse);
            if (result.Result != 0) return;
            // 장비가 바뀌면 능력치 합계도 바뀐다. 시전자에게 새 능력치를, 같은 맵에는 외형을 알린다.
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            foreach (var viewer in ViewersOf(player))
                QueuePublic(viewer, new AppearanceChanged { CharacterId = player.Admission.CharacterId, Appearance = player.Appearance }, PacketId.AppearanceChanged);
        });
    }

    /// <summary>
    /// 스킬 사용은 로직 스레드에서 검증하고 쿨다운을 시작한 뒤 효과를 적용한다.
    /// 검증에서 막히면 쿨다운을 쓰지 않고 시전자에게만 실패를 알린다.
    /// </summary>
    private void UseSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        var kill = ApplySkill(admissionId, player, request);
        if (kill is not null) GrantKillReward(admissionId, player, kill);
    }

    // 로직 스레드에서만 호출한다. 검증·쿨다운·효과 적용·브로드캐스트가 한 틱 안에서 끝난다. 처치했으면 그 정보를 돌려준다.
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

        IEnumerable<PlayerState> viewers = result == SkillUseResult.None ? ViewersOf(player) : [player];
        foreach (var viewer in viewers)
            QueueSkillUsed(viewer, player, skill.SkillId, request.TargetNpcId, result, amount, skill.CooldownMs);
        return kill;
    }

    // 로직 스레드에서만 호출한다. 통과하면 쿨다운이 시작되고 적용할 스킬과 최종 위력을 돌려준다.
    private (SkillUseResult Result, SkillData? Skill, int Power) AcceptSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player || player.Transferring || player.Dead) return (SkillUseResult.Failed, null, 0);
        if (!_skills.TryGet(request.SkillId, out var skill)) return (SkillUseResult.UnknownSkill, null, 0);
        // 직업·레벨 조건에 더해 이 캐릭터가 실제로 배운 스킬인지 본다.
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
        gameLog?.Enqueue(GameEventType.SkillUse, player.Admission.AccountId, player.Admission.CharacterId, skill.SkillId);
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
    /// 스킬·전투 수치와 NPC 배치는 모두 DB가 원본이다. 로직 스레드가 시작할 때 DB 스레드에 읽기를 맡긴다.
    /// 읽기에 실패하면 성공할 때까지 간격을 늘리며 다시 시도한다. 기본값으로 체력 30·보상 0짜리 게임을 조용히 돌리지 않는다.
    /// 다 읽을 때까지 이 Field는 readiness가 내려가 있고(<see cref="CatalogsReady"/>) 새 입장·전이를 받지 않는다.
    /// </summary>
    private void LoadCatalogs()
    {
        _catalogLoadStarted = true;
        LoadCatalog<SkillCatalogData>("skill", done => _dbWorker.Skills(_options.WorldId, done), loaded =>
        {
            _skills.Load(loaded.Skills);
            _logger.LogInformation("Skill catalog loaded. Count={Count}", loaded.Skills.Count);
        });

        LoadCatalog<CombatCatalogData>("combat", done => _dbWorker.CombatCatalog(_options.WorldId, done), loaded =>
        {
            _stats.Load(loaded.ClassStats, loaded.LevelExps);
            _npcTypes.Load(loaded.NpcTypes, loaded.Drops);
            _logger.LogInformation("Combat catalog loaded. ClassStats={ClassStats} NpcTypes={NpcTypes} Drops={Drops}",
                loaded.ClassStats.Count, loaded.NpcTypes.Count, loaded.Drops.Count);

            // NPC 배치는 전투 수치보다 뒤에 읽어야 한다. NPC의 최대 HP가 NpcType 표에서 오기 때문이다.
            LoadCatalog<NpcSpawnCatalogData>("npc spawn", done => _dbWorker.NpcSpawns(_options.WorldId, _options.ServedMapIds, done), spawns =>
            {
                _world.LoadNpcs(spawns.Npcs);
                _npcSpawnsLoaded = true;
                _logger.LogInformation("NPC spawns loaded. Count={Count} Maps={Maps}", _world.NpcCount, string.Join(",", _options.ServedMapIds));
            });
        });
    }

    /// <summary>실패하면 1초, 2초, 4초... 최대 30초 간격으로 계속 다시 읽는다. 실패마다 지표를 올리고 오류 로그를 남긴다.</summary>
    private void LoadCatalog<TData>(string catalog, Action<Action<CharacterServiceResponse<TData>>> read, Action<TData> apply, int attempt = 1, double retryInSeconds = 1)
    {
        // 시도 한 번을 한 사건으로 묶는다. DB 스레드가 이 추적 문맥을 이어받아 DBWorker 호출에 싣고, 결과를 받을 때 다시 되살리므로
        // Field의 실패 로그와 DBWorker의 DB 오류 로그가 같은 상관 ID를 갖는다.
        var previous = Activity.Current;
        var activity = BackgroundActivity.Start($"catalog load {catalog}");
        read(loaded =>
        {
            var outer = Activity.Current;
            using (activity)
            {
                Activity.Current = activity;
                try
                {
                    if (loaded.Result == 0 && loaded.Data is not null)
                    {
                        apply(loaded.Data);
                        _metrics.CatalogLoaded(catalog);
                        return;
                    }

                    _metrics.CatalogLoadFailed(catalog);
                    _logger.LogError("Catalog load failed; retrying. Catalog={Catalog} Attempt={Attempt} Result={Result} RetryInSeconds={Seconds}",
                        catalog, attempt, loaded.Result, retryInSeconds);
                }
                finally { Activity.Current = outer; }
            }
            Schedule(TimeSpan.FromSeconds(retryInSeconds), () => LoadCatalog(catalog, read, apply, attempt + 1, Math.Min(retryInSeconds * 2, 30)));
        });
        // 로직 스레드는 이 span 안에 머물지 않는다. 다음 일감이 이 사건에 매달리지 않게 원래대로 돌린다.
        Activity.Current = previous;
    }

    /// <summary>
    /// 기동 때 읽는 표를 모두 읽었는가. 읽기가 시작되기 전(단위 테스트처럼 루프를 돌리지 않는 경우)에는 따지지 않는다.
    /// 읽기 시작 뒤에는 실패한 표가 하나라도 있으면 false이고, readiness와 입장·전이 허용이 이 값을 따른다.
    /// </summary>
    public bool CatalogsReady => !_catalogLoadStarted
        || (_skills.Loaded && _stats.Loaded && _npcTypes.Loaded && _npcSpawnsLoaded);

    /// <summary>
    /// 링크가 내보낼 것을 로직 스레드 왕복 한 번으로 모두 가져간다. 로직 스레드는 이 요청을 들어오는 즉시 처리한다.
    /// 링크는 <see cref="OutboundReady"/> 신호를 받으면 이것을 부른다.
    /// </summary>
    public Task<FieldOutbound> TakeOutboundAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() => new FieldOutbound(TakeTransfers(gatewayInstanceId), TakePublicPackets(gatewayInstanceId)), token);

    private FieldTransferRequest[] TakeTransfers(string gatewayInstanceId)
    {
        var now = _time.GetTimestamp();
        var result = new List<FieldTransferRequest>();
        var deferred = new List<(FieldTransferRequest Request, long EnqueuedAt)>();
        var dropped = 0;
        while (_transferRequests.TryDequeue(out var queued))
        {
            if (queued.Request.SessionId.Length > 0 && _world.TryGet(queued.Request.AdmissionId, out var player) && player.Admission.GatewayInstanceId == gatewayInstanceId) result.Add(queued.Request);
            else if (_time.GetElapsedTime(queued.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(queued);
            else
            {
                dropped++;
                // 요청을 버렸는데 전이 중 표시를 남기면 아무도 끄지 않아 캐릭터가 그 자리에서 얼어붙는다.
                if (_world.TryGet(queued.Request.AdmissionId, out var waiting)) CancelPlayerTransfer(waiting);
            }
        }
        foreach (var queued in deferred) _transferRequests.Enqueue(queued);
        ReportDropped("transfer request", dropped);
        return result.ToArray();
    }

    private RoutedPublicPacket[] TakePublicPackets(string gatewayInstanceId)
    {
        var now = _time.GetTimestamp();
        var result = new List<RoutedPublicPacket>();
        var deferred = new List<RoutedPublicPacket>();
        var dropped = 0;
        while (_publicPackets.TryDequeue(out var packet))
        {
            if (packet.GatewayInstanceId == gatewayInstanceId) { result.Add(packet); ReleasePending(packet.AdmissionId); }
            else if (_time.GetElapsedTime(packet.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(packet);
            // 버리는 패킷의 버퍼는 여기서 반납한다. 보내는 쪽까지 가지 못하므로 그쪽 반납 경로를 타지 않는다.
            else { dropped++; ReleasePending(packet.AdmissionId); ArrayPool<byte>.Shared.Return(packet.Buffer); }
        }
        foreach (var packet in deferred) _publicPackets.Enqueue(packet);
        ReportDropped("public packet", dropped);
        return result.ToArray();
    }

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
        var total = Interlocked.Increment(ref _rejectedQueueItems);
        // 가득 찬 큐는 거절이 초당 수백 번 일어난다. 줄마다 경고를 남기면 로그가 부하가 되므로 큐마다 10초에 한 줄이다.
        // 전체 수는 field_queue_rejected_total이 센다.
        if (LogThrottle.Shared.TryPass($"field-queue-full:{queue}", out var suppressed))
            _logger.LogWarning("Field queue is full. Queue={Queue} Total={Total} Suppressed={Suppressed}", queue, total, suppressed);
    }

    public Task<bool> PrepareTransferAsync(FieldTransferPrepareRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            // 종료 중이면 전이도 받지 않는다. 받아 두고 곧 저장·반납해 버리면 이동한 쪽이 튕긴다.
            if (_drain.IsDraining || !CatalogsReady) return false;
            // 채널까지 본다. 인스턴스 맵은 Gateway 가 자리를 골라 주는데, 그 자리가 이 Field 가 아니면
            // 예약만 쌓이고 입장은 거절된다 — 예약 단계에서 막는 편이 원인을 훨씬 빨리 드러낸다.
            if (request.WorldId != _options.WorldId || !_options.ServedMapIds.Contains(request.TargetMapId)
                || (request.TargetChannelId != 0 && request.TargetChannelId != _options.ChannelId)
                || !Guid.TryParseExact(request.TransferId, "N", out _)) return false;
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

    public Task<FieldJoinResponse> ActivateTransferAsync(FieldTransferCommitRequest transfer, FieldJoinRequest join, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse>(done =>
        {
            var prepared = _transferReservations.Remove(transfer.TransferId, out var expiry) && expiry >= _time.GetUtcNow();
            if (prepared) Join(join, done);
            else done(new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest });
        }, token);

    public Task<bool> CommitTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            if (!_world.TryGet(transfer.AdmissionId, out var player) || player.Admission.GatewayInstanceId != transfer.GatewayInstanceId
                || player.Admission.SessionId != transfer.SessionId || player.RouteEpoch != transfer.RouteEpoch || !player.Transferring)
            {
                done(false);
                return;
            }
            // 목적지가 막혀 있으면 전이를 접고 원래 자리로 돌려 놓는다. 그대로 두면 "전이 중"에 갇혀 이동도 전투도 못 한다.
            if (!MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY))
            {
                player.CancelTransfer();
                done(false);
                return;
            }
            SaveForTransfer(player, transfer, done);
        }, token);

    /// <summary>
    /// 도착 자리를 저장하고 lease를 반납한다. 진행 중인 주기 저장이 있으면 끝날 때까지 다음 틱마다 다시 본다 —
    /// 겹쳐 보내면 두 저장이 같은 version으로 경쟁해 하나가 VersionConflict가 된다.
    /// </summary>
    private void SaveForTransfer(PlayerState player, FieldTransferCommitRequest transfer, Action<bool> done)
    {
        if (player.Saving) { OnNextTick(() => SaveForTransfer(player, transfer, done)); return; }
        var save = player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY);
        SendSave(player, save, DbLane.Admission, saved =>
        {
            if (saved.Result != 0 || saved.Data is null) { player.CancelTransfer(); done(false); return; }
            _dbWorker.Release(save, _ =>
            {
                _registry.Leave(transfer.GatewayInstanceId, transfer.AdmissionId);
                done(true);
            });
        });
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

            CancelPlayerTransfer(player);
            return true;
        }, token);

    // 도착 Field 가 없어 취소된 포털 전이가 매 틱 다시 시작되며 Gateway 를 두드리지 않게, 잠시 쉬고 다시 시도한다.
    // 로직 스레드에서만 부른다.
    private void CancelPlayerTransfer(PlayerState player)
    {
        player.CancelTransfer();
        player.PortalRetryNotBefore = _time.GetTimestamp() + PortalRetryDelayTicks;
    }

    private long PortalRetryDelayTicks => (long)(_time.TimestampFrequency * 3);

    /// <summary>
    /// 이 입장의 주인 Gateway 가 바뀌었다. 내려가는 Gateway 가 남긴 기록을 집은 쪽이 부른다.
    ///
    /// 하는 일은 재개와 같다 — 세션 ID 를 갈아 끼우고 시야 기억을 지운다. 다른 것은 주인 이름도
    /// 함께 바뀐다는 것이고, 그래서 이 뒤로는 새 Gateway 의 갱신만 통한다.
    /// </summary>
    public Task<FieldJoinResponse?> HandoverAsync(FieldHandoverRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse?>(() =>
        {
            if (!_registry.Handover(request.PreviousGatewayInstanceId, request.GatewayInstanceId, request.AdmissionId, request.SessionId, out var player))
                return null;
            player.Vision.Reset();
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            QueueSkillList(player);
            QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
            _logger.LogInformation("Admission handed over. Character={CharacterId} From={PreviousGateway} To={GatewayInstanceId}",
                player.Admission.CharacterId, request.PreviousGatewayInstanceId, request.GatewayInstanceId);
            return new FieldJoinResponse
            {
                Result = (int)FieldAdmissionResult.None,
                GatewayInstanceId = request.GatewayInstanceId,
                AdmissionId = request.AdmissionId,
                CharacterId = player.Admission.CharacterId,
                WorldId = player.Admission.WorldId,
                ChannelId = player.Admission.ChannelId,
                MapId = player.MapId,
                SpawnX = player.X,
                SpawnY = player.Y,
            };
        }, token);

    /// <summary>
    /// 끊겼던 클라이언트가 새 연결로 돌아왔다. 캐릭터는 월드에 그대로 있었으므로 세션 ID만 갈아 끼운다.
    /// 클라이언트 쪽 화면은 비어 있으니 시야 기억을 지워 다음 주기가 전부 Enter로 다시 채우게 한다.
    /// </summary>
    public Task<FieldJoinResponse?> ResumeAsync(FieldResumeRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse?>(() =>
        {
            if (!_registry.Rebind(request.GatewayInstanceId, request.AdmissionId, request.SessionId, out var player)) return null;
            player.Vision.Reset();
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            QueueSkillList(player);
            QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
            _logger.LogInformation("Session resumed. Character={CharacterId} Admission={AdmissionId}", player.Admission.CharacterId, request.AdmissionId);
            return new FieldJoinResponse
            {
                Result = (int)FieldAdmissionResult.None,
                GatewayInstanceId = request.GatewayInstanceId,
                AdmissionId = request.AdmissionId,
                CharacterId = player.Admission.CharacterId,
                WorldId = player.Admission.WorldId,
                ChannelId = player.Admission.ChannelId,
                MapId = player.MapId,
                SpawnX = player.X,
                SpawnY = player.Y,
            };
        }, token);

    /// <summary>
    /// GM이 DB를 직접 바꿨다. 인벤토리 사본을 다시 읽어 클라이언트에도 보낸다.
    /// Field는 인벤토리를 메모리에 들고 있으므로, 이 경로가 없으면 지급한 아이템이 재접속 전까지 보이지 않는다.
    /// </summary>
    public Task<bool> RefreshInventoryAsync(FieldRefreshRequest request, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId)
            {
                done(false);
                return;
            }

            _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment =>
            {
                if (equipment is not { Result: 0, Data: not null } || !IsCurrent(request.AdmissionId, player)) { done(false); return; }
                ShowReloadedEquipment(player, equipment);
                QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
                _logger.LogInformation("Inventory refreshed by ops. Character={CharacterId}", player.Admission.CharacterId);
                done(true);
            });
        }, token);

    /// <summary>
    /// 이 캐릭터의 파티 명단을 갈아 끼운다. 처치 보상 때 경험치를 나눌 대상을 고르는 근거다.
    /// </summary>
    public Task<bool> SetPartyAsync(FieldPartyRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId) return false;
            player.SetPartyMembers(request.MemberCharacterIds);
            return true;
        }, token);

    /// <summary>
    /// 운영 명령으로 캐릭터를 옮긴다. 맵은 그대로 두고 좌표만 바꾼다.
    /// 걸을 수 없는 칸으로는 옮기지 않는다 — GM 실수 한 번으로 캐릭터가 벽 안에 갇히면 그것을 푸는 도구가 또 필요해진다.
    /// </summary>
    public Task<bool> TeleportAsync(FieldTeleportRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId
                || player.MapId != request.MapId || player.Transferring
                || !MapCatalog.IsWalkable(request.MapId, request.X, request.Y)) return false;
            player.MoveTo(request.X, request.Y);
            _world.Reposition(player);
            _logger.LogInformation("Ops teleport applied. Character={CharacterId} Map={MapId} X={X} Y={Y}",
                player.Admission.CharacterId, request.MapId, request.X, request.Y);
            return true;
        }, token);

    public Task<bool> LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            var player = Withdraw(gatewayInstanceId, admissionId);
            if (player is null) done(true);
            else SaveAndRelease(player, done);
        }, token);

    /// <summary>등록소와 월드에서 뺀다. 거래 중이었으면 그 자리에서 깬다 — 남은 쪽이 영영 기다리지 않게.</summary>
    private PlayerState? Withdraw(string gatewayInstanceId, string admissionId)
    {
        var player = _registry.Leave(gatewayInstanceId, admissionId);
        if (player is null) return null;
        _pendingBySession.Remove(admissionId);
        CancelTrade(player.Admission.CharacterId);
        return player;
    }

    /// <summary>
    /// 종료 절차. 접속 중인 캐릭터를 모두 저장하고 writer lease를 반납한다.
    ///
    /// 이 단계가 없으면 정상 종료해도 마지막 저장 이후의 진행 — 최대 <c>SaveIntervalSeconds</c>(5초)만큼의
    /// 위치·HP·경험치 — 이 그냥 사라진다. 로직 스레드와 DB 스레드는 아직 돌고 있으므로 퇴장과 같은 절차를 그대로 쓴다.
    /// 실패한 캐릭터는 로그에 남긴다 — 조용히 잃는 것이 가장 나쁘다.
    /// </summary>
    public async Task DrainAsync(CancellationToken token)
    {
        var (count, failed) = await OnLoopAsync<(int Count, List<PlayerState> Failed)>(done =>
        {
            var leaving = _world.Players.ToArray()
                .Select(player => Withdraw(player.Admission.GatewayInstanceId, player.Admission.AdmissionId))
                .OfType<PlayerState>().ToList();
            SaveAndReleaseAll(leaving, failedPlayers => done((leaving.Count, failedPlayers)));
        }, token);

        foreach (var player in failed)
            _logger.LogError("Drain failed to save a character. Character={CharacterId} Admission={AdmissionId}", player.Admission.CharacterId, player.Admission.AdmissionId);
        // 로그 문구가 아니라 종료 코드로 배포 도구에 알린다(ServiceDrainService 가 코드를 남긴다).
        if (failed.Count > 0) _drain.MarkFailed();
        _logger.LogInformation("Field drained. Characters={Count} Failed={Failed}", count, failed.Count);
    }

    /// <summary>주인 Gateway가 갱신하지 않아 만료된 입장을 거둔다. <c>CleanupIntervalSeconds</c>마다 틱이 부른다.</summary>
    private void CleanExpired()
    {
        RemoveExpiredReservations();
        var expired = _registry.TakeExpired().ToList();
        foreach (var player in expired)
        {
            _pendingBySession.Remove(player.Admission.AdmissionId);
            CancelTrade(player.Admission.CharacterId);
        }
        // Gateway 하나가 죽으면 그쪽 접속자가 한꺼번에 만료된다. 종료 절차와 같은 이유로 함께 내보낸다.
        if (expired.Count > 0) SaveAndReleaseAll(expired, _ => { });
    }

    /// <summary>
    /// 여럿을 함께 저장·반납한다. 한 명씩 하면 1인당 DB 왕복 두 번이 그대로 더해져, 인원이 늘면 종료 시한을 넘긴다.
    /// 동시에 진행하는 수는 <see cref="DrainParallelism"/>으로 묶는다 — 종료 절차가 입장 레인 칸을 다 차지하지 않게.
    /// 모두 끝나면 실패한 캐릭터 목록을 넘긴다. 로직 스레드에서만 부르므로 셈에 잠금이 없다.
    /// </summary>
    private void SaveAndReleaseAll(List<PlayerState> players, Action<List<PlayerState>> done)
    {
        var failed = new List<PlayerState>();
        if (players.Count == 0) { done(failed); return; }
        var started = 0;
        var finished = 0;
        for (var slot = 0; slot < Math.Min(DrainParallelism, players.Count); slot++) StartNext();

        void StartNext()
        {
            var player = players[started++];
            SaveAndRelease(player, released =>
            {
                if (!released) failed.Add(player);
                if (++finished == players.Count) done(failed);
                else if (started < players.Count) StartNext();
            });
        }
    }

    /// <summary>
    /// 월드에서 이미 뺀 캐릭터의 마지막 저장과 lease 반납. 마지막 저장이 실패해도 lease는 반드시 반납한다.
    ///
    /// 바로 보내지 못하는 두 경우에는 다음 틱에 다시 본다.
    ///   * 진행 중인 주기 저장이 있다 — 겹쳐 보내면 같은 version으로 경쟁한다. 끝난 뒤에 만들어야 version과 상태 묶음이 최신이다.
    ///   * 재시도 중인 처치 보상이 있다 — 반납한 뒤에는 보상이 소유권 불일치로 거절된다. 다만 퇴장을 오래 붙잡지 않도록
    ///     <see cref="RewardRetryLeaveWait"/>까지만 기다린다.
    /// </summary>
    private void SaveAndRelease(PlayerState player, Action<bool> done) => SaveAndRelease(player, done, _time.GetTimestamp());

    private void SaveAndRelease(PlayerState player, Action<bool> done, long startedAt)
    {
        var waitingForReward = _rewardRetries.ContainsValue(player.Admission.CharacterId) && _time.GetElapsedTime(startedAt) < RewardRetryLeaveWait;
        if (player.Saving || waitingForReward) { OnNextTick(() => SaveAndRelease(player, done, startedAt)); return; }

        var save = player.CreateSave();
        Persist(player, save, DbLane.Admission, saved =>
        {
            if (!saved)
            {
                _metrics.LeaveSaveFailed();
                _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.", player.Admission.CharacterId);
            }
            _dbWorker.Release(save, released => done(released.Result == 0));
        });
    }

    // ---- 로직 스레드 ------------------------------------------------------------------

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(RunLoop) { IsBackground = true, Name = "field-logic" };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        // 다음 틱까지 기다리는 중이면 곧바로 깨워 멈추게 한다.
        _logic.Post(() => { });
        _thread?.Join();
        return Task.CompletedTask;
    }

    public void Dispose() => _stopping.Dispose();

    /// <summary>
    /// 로직 스레드의 본체.
    ///   1. 큐에 들어온 일감(패킷·DB 결과·내부 요청)을 바로 처리한다.
    ///   2. 틱 시각이 됐으면 틱을 돈다.
    ///   3. 할 일이 없으면 다음 틱까지 남은 시간만큼 기다린다. 그 사이 일감이 들어오면 즉시 깨어난다.
    /// </summary>
    private void RunLoop()
    {
        LoadCatalogs();
        // 큐 깊이와 틱 나이는 지표를 읽는 순간 계산한다. 루프가 멈춰도 값이 낡지 않는다.
        _metrics.ObserveLoop(() => _logic.Count, () => _publicPackets.Count, () => _transferRequests.Count, () => SinceLastTick);
        var tickPeriod = (long)(TickPeriod.TotalSeconds * _time.TimestampFrequency);
        var nextTickAt = _time.GetTimestamp();
        while (!_stopping.IsCancellationRequested)
        {
            // 예외 한 번이 이 스레드를 죽이면 종료 경로(DrainAsync)가 기댈 곳이 없어 저장·lease 반납 없이 시한에 걸린다.
            // 일감 예외(RunCommand)와 같은 정책으로, 로그와 지표를 남기고 계속 돈다.
            try
            {
                ProcessCommands();
                var now = _time.GetTimestamp();
                if (now >= nextTickAt)
                {
                    RunTick(now);
                    // 밀렸으면 몰아서 따라잡지 않고 지금부터 한 주기 뒤로 잡는다.
                    nextTickAt += tickPeriod;
                    if (nextTickAt <= now) nextTickAt = now + tickPeriod;
                }
                SignalOutbound();
            }
            catch (Exception exception)
            {
                _metrics.TickFailed();
                _logger.LogError(exception, "Field logic loop failed. The loop continues.");
            }

            var untilNextTick = _time.GetElapsedTime(_time.GetTimestamp(), nextTickAt);
            if (untilNextTick > TimeSpan.Zero) _logic.WaitForWork(untilNextTick);
        }
    }

    /// <summary>
    /// 지금 큐에 있는 만큼만 처리한다. 일감이 끊임없이 들어와도 틱이 밀리지 않도록, 처리하는 동안 새로 들어온 것은 다음 바퀴에서 본다.
    /// </summary>
    private void ProcessCommands()
    {
        for (var remaining = _logic.Count; remaining > 0 && _logic.TryTake(out var command); remaining--)
        {
            RunCommand(command);
            _commandsSinceTick++;
        }
    }

    /// <summary>
    /// 게임 세계의 한 번의 전진(이동·NPC·시야·주기 저장·예약된 일). 루프와 분리해 두면 테스트가 시간을 직접 움직이며
    /// DB 결과가 돌아온 뒤의 다음 틱을 재현할 수 있다. 큐에 남은 일감을 먼저 처리한다.
    /// </summary>
    internal void RunTick(long tickStart)
    {
        ProcessCommands();
        // 밀린 정도는 "직전 틱 시작부터 이번 틱 시작까지 - 주기"로 잰다.
        var delay = _previousTickStart == 0 ? TimeSpan.Zero : _time.GetElapsedTime(_previousTickStart, tickStart) - TickPeriod;
        _previousTickStart = tickStart;
        // 헬스체크가 로직 스레드 밖에서 읽는다. 루프가 멈추면 이 값이 늙는 것이 곧 장애 신호다.
        Interlocked.Exchange(ref _lastTickAt, tickStart);
        _metrics.RecordCharacters(_world.Players.Count);

        _world.Tick(_time.GetTimestamp());
        foreach (var player in _world.Players)
        {
            if (player.Transferring || player.Dead || tickStart < player.PortalRetryNotBefore || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal)) continue;
            // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
            if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); continue; }
            if (!player.BeginTransfer()) continue;
            QueueTransfer(new FieldTransferRequest { TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId, RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = portal.TargetMapId, TargetX = portal.TargetX, TargetY = portal.TargetY });
        }
        Interlocked.Increment(ref _tick);
        // 시야 계산과 직렬화를 로직 스레드 안에서 한다. 월드 상태를 만지는 유일한 스레드라 잠금이 없고,
        // Gateway 링크는 만들어진 바이트를 큐에서 가져가기만 하면 된다.
        if (_tick % _options.AoiIntervalTicks == 0) PublishVision();
        ReportAnomalies();
        _dueSaves.Clear();
        _world.CollectDueSaves(tickStart, _dueSaves);
        foreach (var (player, save) in _dueSaves) Persist(player, save, DbLane.Save);
        RunNextTickWork();
        RunScheduled(tickStart);
        var cleanupInterval = (long)(_options.CleanupIntervalSeconds * _time.TimestampFrequency);
        if (_nextCleanupAt == 0) _nextCleanupAt = tickStart + cleanupInterval;
        else if (tickStart >= _nextCleanupAt) { CleanExpired(); _nextCleanupAt = tickStart + cleanupInterval; }
        // 음수 delay(조금 일찍 돈 경우)는 밀린 것이 아니므로 0으로 본다.
        _metrics.RecordTick(_time.GetElapsedTime(tickStart), delay > TimeSpan.Zero ? delay : TimeSpan.Zero, _commandsSinceTick);
        _commandsSinceTick = 0;
    }

    // 루프 경계의 예외 격리를 단위 테스트로 확인할 때도 실제 큐를 사용한다.
    internal void EnqueueLoopCommand(Action command) => _logic.Post(command);

    /// <summary>바깥에서 들어온 일감을 큐에 넣는다. 상한을 넘었으면 버리고 거절을 센다.</summary>
    private bool TryPost(Action command)
    {
        if (_logic.TryPost(command)) return true;
        ReportRejected("command");
        return false;
    }

    /// <summary>다음 틱에 다시 볼 일을 맡긴다. 시각이 아니라 틱 수로 세므로 진행 중인 저장을 기다리는 데 쓴다.</summary>
    private void OnNextTick(Action work) => _nextTick.Add(work);

    private void RunNextTickWork()
    {
        if (_nextTick.Count == 0) return;
        // 일감이 자기를 다시 맡기면 새 목록에 들어가 다음 틱에 돈다. 같은 틱 안에서 끝없이 돌지 않는다.
        var due = _nextTick;
        _nextTick = [];
        foreach (var work in due) RunCommand(work);
    }

    /// <summary><paramref name="delay"/> 뒤의 첫 틱에 할 일을 맡긴다(재시도 간격). 틱마다 시각을 보므로 오차는 한 틱 이내다.</summary>
    private void Schedule(TimeSpan delay, Action work)
        => _scheduled.Enqueue(work, _time.GetTimestamp() + (long)(delay.TotalSeconds * _time.TimestampFrequency));

    private void RunScheduled(long now)
    {
        while (_scheduled.TryPeek(out _, out var dueAt) && dueAt <= now) RunCommand(_scheduled.Dequeue());
    }

    /// <summary>
    /// 보낼 것이 생기면 완료되는 신호. 링크는 가져가기 <b>전에</b> 이것을 잡아 두고, 가져간 것을 다 보낸 뒤 기다린다 —
    /// 가져간 뒤에 잡으면 그 사이에 쌓인 패킷의 신호를 놓친다.
    /// </summary>
    public Task OutboundReady => Volatile.Read(ref _outboundReady).Task;

    private void SignalOutbound()
    {
        if (!_outboundQueued) return;
        _outboundQueued = false;
        Interlocked.Exchange(ref _outboundReady, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    private void QueueTransfer(FieldTransferRequest request)
    {
        _transferRequests.Enqueue((request, _time.GetTimestamp()));
        _outboundQueued = true;
    }

    // ---- 저장 ------------------------------------------------------------------------

    /// <summary>
    /// 저장을 DB 스레드에 맡기고, 결과가 돌아오면 캐릭터의 저장 상태(version·진행 중 표시)를 갱신한다.
    /// 끝나면 성공 여부로 <paramref name="done"/>을 부른다.
    /// </summary>
    private void Persist(PlayerState player, PlayerSave save, DbLane lane, Action<bool>? done = null)
        => SendSave(player, save, lane, saved =>
        {
            var succeeded = saved.Result == 0 && saved.Data is not null;
            if (succeeded) player.Saved(saved.Data!, save);
            else
            {
                player.SaveFailed();
                _metrics.SaveFailed(saved.Result);
                _logger.LogWarning("Player runtime save failed. Character={CharacterId} Result={Result}", player.Admission.CharacterId, saved.Result);
            }
            // 주기 저장 도중 사망·부활했다면 그 결과는 앞 저장에 없으므로, 바로 최신 상태를 한 번 더 보낸다.
            // 이미 월드에서 빠진 캐릭터는 퇴장 절차가 마지막 저장을 맡으므로 여기서 보내지 않는다.
            if (player.UrgentSavePending && IsCurrent(player.Admission.AdmissionId, player) && player.TryBeginSave(out var urgent))
                Persist(player, urgent, DbLane.Save);
            done?.Invoke(succeeded);
        });

    /// <summary>
    /// 저장을 DBWorker에 보낸다. 앞선 저장의 결과를 모르는 채(응답 유실·시간 초과)라면 새 저장보다 <b>먼저 그 저장을 같은 RequestId로</b> 다시 보낸다.
    /// DB가 이미 반영했다면 영수증이 첫 결과(새 버전)를 돌려주어 Field가 버전을 따라잡고, 아니면 이제 반영된다.
    /// 이 확인 없이 새 RequestId로 새 저장을 보내면 DB 버전이 앞서 있어 영구 VersionConflict가 된다.
    /// 같은 캐릭터의 저장은 같은 DB 스레드 줄에 서므로 다시 보낸 것이 언제나 먼저 처리된다.
    /// </summary>
    private void SendSave(PlayerState player, PlayerSave save, DbLane lane, Action<CharacterServiceResponse<RuntimeData>> done)
    {
        var unconfirmed = player.UnconfirmedSave;
        if (unconfirmed is null) { SendNewSave(player, save, lane, done); return; }

        _dbWorker.Save(unconfirmed, lane, replayed =>
        {
            if (replayed.Result == 0 && replayed.Data is not null)
            {
                player.AdoptSavedVersion(replayed.Data);
                SendNewSave(player, save with { Version = replayed.Data.StateVersion }, lane, done);
            }
            // 다시 보낸 것도 결과를 모른다. 새 저장을 보내 봐야 버전이 어긋나므로 이번 저장은 보내지 않는다.
            else if (IsOutcomeUnknown(replayed.Result)) done(replayed);
            else
            {
                player.DropUnconfirmedSave();
                SendNewSave(player, save, lane, done);
            }
        });
    }

    private void SendNewSave(PlayerState player, PlayerSave save, DbLane lane, Action<CharacterServiceResponse<RuntimeData>> done)
        => _dbWorker.Save(save, lane, saved =>
        {
            if (IsOutcomeUnknown(saved.Result)) player.RememberUnconfirmedSave(save);
            done(saved);
        });

    private void RunCommand(Action command)
    {
        try { command(); }
        catch (Exception exception)
        {
            _metrics.CommandFailed();
            _logger.LogError(exception, "Field command failed.");
        }
    }

    /// <summary>
    /// 로직 스레드 밖(내부 HTTP 요청·종료 처리·Gateway 링크)에서 로직 스레드에 일을 맡기고 결과를 기다리는 입구다.
    /// <paramref name="start"/>는 로직 스레드에서 돌고, 일이 끝나면(DB 왕복을 거친 뒤일 수도 있다) 받은 함수로 결과를 넘긴다.
    /// 기다리는 것은 부른 쪽(HTTP 스레드)이고 로직 스레드는 기다리지 않는다. 큐가 가득 찼으면 맡기지 않고 실패로 돌려준다.
    /// </summary>
    private Task<T> OnLoopAsync<T>(Action<Action<T>> start, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 부른 쪽의 추적 문맥을 로직 스레드로 넘긴다. 거기서 DB 스레드에 맡기는 요청이 이 문맥을 이어받아
        // 입장 요청이 Gateway부터 DBWorker까지 한 트레이스로 이어진다.
        var caller = Activity.Current;
        var posted = TryPost(() =>
        {
            var previous = Activity.Current;
            Activity.Current = caller;
            try { start(result => completion.TrySetResult(result)); }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { Activity.Current = previous; }
        });
        if (!posted) completion.SetException(new InvalidOperationException("Field logic queue is full."));
        return completion.Task.WaitAsync(token);
    }

    /// <summary>로직 스레드에서 한 번에 끝나는 일을 맡기고 결과를 기다린다.</summary>
    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token) => OnLoopAsync<T>(done => done(operation()), token);

    /// <summary>
    /// 이번 주기에 각 세션이 알아야 할 것을 만든다. 로직 스레드에서만 부른다.
    /// </summary>
    private void PublishVision()
    {
        var cycle = ++_aoiCycle;
        var tick = Interlocked.Read(ref _tick);
        var timestamp = _time.GetTimestamp();
        foreach (var player in _world.Players)
        {
            if (_pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) >= _options.MaxPendingAoiPacketsPerSession)
            {
                // 밀린 세션은 이번 주기를 통째로 건너뛴다. 시야 기억을 갱신하지 않았으므로 다음 주기가
                // 그동안의 차이를 한 번에 담는다 — 오래된 위치 delta가 최신 하나로 합쳐지는 자리가 여기다.
                player.Vision.SkippedCycles++;
                _metrics.AoiCycleSkipped();
                continue;
            }
            player.Vision.SkippedCycles = 0;
            _aoi.Publish(player, cycle, tick, timestamp, this);
        }
    }

    /// <summary>
    /// 사람답지 않은 흔적을 로그와 지표로만 남긴다. 여기서 계정을 막지 않는다 —
    /// 임계값이 실제 자료로 검증되기 전에는 정상 플레이를 잘못 잡을 가능성이 더 크다.
    /// </summary>
    private void ReportAnomalies()
    {
        foreach (var player in _world.Players)
        {
            while (player.Anomalies.TryTakeRaised(out var kind))
            {
                _metrics.AnomalyDetected(kind);
                _logger.LogWarning("Anomaly observed. Kind={Kind} Character={CharacterId} Account={AccountId}",
                    kind, player.Admission.CharacterId, player.Admission.AccountId);
                // 사람이 볼 수 있는 검토 목록에도 올린다. 로직 스레드는 결과를 기다리지 않는다.
                ReportAnomalyToReviewQueue(player.Admission.WorldId, player.Admission.AccountId, player.Admission.CharacterId, kind);
            }
        }
    }

    /// <summary>
    /// 관찰 기록을 운영이 볼 수 있는 곳에 남긴다.
    ///
    /// 로직 스레드에서 부르므로 <b>기다리지 않는다</b> — 보고는 스레드 풀에서 보내고 결과를 돌려받지 않는다.
    /// 캐릭터 상태를 바꾸지 않으므로 순서를 지키는 DB 스레드 줄에 세울 이유도 없다.
    /// 실패해도 게임에는 아무 영향이 없어야 하고, 그 대신 조용히 사라지지 않도록 실패를 로그로 남긴다.
    /// </summary>
    private void ReportAnomalyToReviewQueue(int worldId, long accountId, long characterId, string kind)
        => Task.Run(() =>
        {
            var request = new AnomalyReportRequest { WorldId = worldId, AccountId = accountId, CharacterId = characterId, Kind = kind };
            if (!_dbWorker.ReportAnomaly(request))
                _logger.LogWarning("Anomaly report was not stored. Character={CharacterId} Kind={Kind}", characterId, kind);
        }).Observe(_logger, "anomaly report");

    bool IAoiPacketSink.QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) => QueuePublic(viewer, message, id);

    /// <summary>큐에 실었으면 true. 상한·프레임 크기로 버렸으면 false.</summary>
    private bool QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets) { ReportRejected("public packet"); return false; }
        // 프레임 상한을 넘는 패킷은 버린다. 예전에는 여기서 예외가 나 그 맵의 링크 전체가 끊겼다.
        // 나눠 보내는 것은 만드는 쪽(AoiPublisher)의 몫이고, 여기는 그것이 실패했을 때의 마지막 방어선이다.
        if (!_publicFrame.TryWrite(message, (ushort)packetId, out var frame))
        {
            _metrics.PacketOversized();
            _logger.LogError("Dropped an oversized packet. Id={PacketId}", packetId);
            return false;
        }

        // 직렬화 버퍼는 로직 스레드 하나만 쓰므로 계속 되쓰고, 큐에 실을 사본만 풀에서 빌린다.
        // 빌린 배열은 요청한 길이보다 클 수 있어 길이를 함께 들고 다닌다 — 링크로는 그 길이만 나간다.
        var buffer = ArrayPool<byte>.Shared.Rent(frame.Length);
        frame.Span.CopyTo(buffer);
        _metrics.SnapshotSent(frame.Length);
        _pendingBySession[player.Admission.AdmissionId] = _pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) + 1;
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, buffer, frame.Length, _time.GetTimestamp()));
        _outboundQueued = true;
        return true;
    }

    private void ReleasePending(string admissionId)
    {
        if (!_pendingBySession.TryGetValue(admissionId, out var pending)) return;
        if (pending <= 1) _pendingBySession.Remove(admissionId);
        else _pendingBySession[admissionId] = pending - 1;
    }

    /// <summary>처치한 NPC 한 마리. 보상 요청에 필요한 정보만 담는다.</summary>
    private sealed record Kill(long NpcId, NpcTypeData Type, long DeathSequence);
}

/// <summary>Gateway 링크가 한 번에 가져가는 것들.</summary>
public sealed record FieldOutbound(FieldTransferRequest[] Transfers, RoutedPublicPacket[] Packets);
/// <summary>
/// Gateway 로 넘길 클라이언트 패킷 하나.
///
/// <paramref name="Buffer"/> 는 <see cref="ArrayPool{T}"/> 에서 빌린 것이라 <paramref name="Length"/> 보다 클 수 있다.
/// 링크로 나가는 것도, 돌려줄 때 세는 것도 언제나 <paramref name="Length"/> 다.
/// 보낸 쪽(FieldGameServer)이 프레임을 쓴 뒤 곧바로 반납한다.
/// </summary>
public sealed record RoutedPublicPacket(string GatewayInstanceId, string SessionId, string AdmissionId, long RouteEpoch,
    byte[] Buffer, int Length, long EnqueuedAt);
