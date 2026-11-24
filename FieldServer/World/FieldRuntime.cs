using FieldServer.Infrastructure;
using SharedObservability;
using SharedProtocol;
using System.Collections.Concurrent;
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
///
/// 책임별로 파일을 나눴다.
///   * FieldRuntime.cs — 상태, 입장, 클라이언트 패킷 분배
///   * FieldRuntime.Loop.cs — 로직 스레드 본체, 틱, 일감 맡기기
///   * FieldRuntime.Outbound.cs — Gateway 로 내보낼 큐
///   * FieldRuntime.Persistence.cs — 캐릭터 저장
///   * FieldRuntime.Session.cs — 재개·주인 교체·퇴장·종료
///   * FieldRuntime.Transfer.cs — 포털·채널 전이
///   * FieldRuntime.Ops.cs — 운영 명령
///   * FieldRuntime.Catalogs.cs — 기동 때 읽는 표
///   * FieldRuntime.Combat.cs / .Skills.cs / .Content.cs / .Trade.cs — 게임 콘텐츠
/// </summary>
public sealed partial class FieldRuntime(
    AdmissionRegistry registry,
    FieldWorld world,
    AoiPublisher aoi,
    SkillCatalog skills,
    StatCatalog stats,
    NpcTypeCatalog npcTypes,
    DbOperationProcessor dbWorker,
    LogicQueue logic,
    FieldOptions options,
    TimeProvider time,
    ILogger<FieldRuntime> logger,
    FieldMetrics? metrics = null,
    ServiceDrainState? drain = null,
    GameLogClient? gameLog = null) : IHostedService, IDisposable, IAoiPacketSink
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
    private static readonly TimeSpan[] RewardRetryDelays =
        [.. new[] { 1, 2, 4, 8, 15, 30 }.Select(seconds => TimeSpan.FromSeconds(seconds))];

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
    private readonly GameLogClient? _gameLog = gameLog;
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
            done(new FieldJoinResponse
            {
                Result = (int)FieldAdmissionResult.Full,
                AdmissionId = request.AdmissionId,
                GatewayInstanceId = request.GatewayInstanceId,
            });
            return;
        }

        if (_registry.TryGetJoin(request, out var existing))
        {
            done(existing);
            return;
        }

        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        _dbWorker.Acquire(request, owner, acquired => OnJoinLeaseAcquired(request, owner, acquired, done));
    }

    private void OnJoinLeaseAcquired(
        FieldJoinRequest request, string owner, CharacterServiceResponse<RuntimeData> acquired, Action<FieldJoinResponse> done)
    {
        if (acquired.Result != 0 || acquired.Data is null)
        {
            done(new FieldJoinResponse
            {
                Result = (int)FieldAdmissionResult.InvalidRequest,
                AdmissionId = request.AdmissionId,
                GatewayInstanceId = request.GatewayInstanceId,
            });
            return;
        }

        var response = _registry.Join(request, acquired.Data);
        if (response.Result != 0)
        {
            var data = acquired.Data;
            var release = new PlayerSave(request.WorldId, request.CharacterId, owner, data.OwnerEpoch, data.StateVersion,
                data.MapId, data.PositionX, data.PositionY, data.Hp, data.DeadAtUnixMs, string.Empty);
            _dbWorker.Release(release, _ => done(response));
            return;
        }

        // 입장 직후 레벨·경험치·골드와 합산된 능력치를 한 번 알려 준다. 클라이언트는 이 값으로 상태창을 채운다.
        if (_world.TryGet(request.AdmissionId, out var player))
        {
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
        }

        done(response);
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
            if (!TryGetRoutedPlayer(gatewayInstanceId, sessionId, admissionId, routeEpoch, out _))
            {
                return;
            }

            _world.ApplyMove(admissionId, input, timestamp);
        });
    }

    /// <summary>
    /// 이동이 아닌 클라이언트 패킷을 로직 큐에 넣고 바로 돌아온다. 처리는 로직 스레드가 들어오는 즉시 한다.
    /// 한 플레이어의 패킷은 들어온 순서대로 처리된다 — 큐가 하나이고 꺼내는 스레드도 하나다.
    /// </summary>
    public void QueueClientPacket(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, byte[] publicPacket)
    {
        if (publicPacket.Length < PacketHeader.Size || publicPacket.Length > PacketHeader.MaxFrameSize)
        {
            return;
        }

        TryPost(() => HandleClientPacket(gatewayInstanceId, sessionId, admissionId, routeEpoch, publicPacket));
    }

    /// <summary>패킷을 보낸 연결이 지금도 이 캐릭터의 주인(Gateway·세션·route epoch)인가.</summary>
    private bool TryGetRoutedPlayer(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, out PlayerState player)
        => _world.TryGet(admissionId, out player) && player.Admission.GatewayInstanceId == gatewayInstanceId
            && player.Admission.SessionId == sessionId && player.RouteEpoch == routeEpoch;

    private void HandleClientPacket(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, byte[] publicPacket)
    {
        if (!TryGetRoutedPlayer(gatewayInstanceId, sessionId, admissionId, routeEpoch, out var player))
        {
            return;
        }

        switch ((PacketId)PacketHeader.ReadId(publicPacket))
        {
            case PacketId.EquipmentInventoryRequest:
                QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment },
                    PacketId.EquipmentInventoryResponse);
                return;

            case PacketId.SkillListRequest:
                QueueSkillList(player);
                return;

            case PacketId.UseSkillRequest:
                var useSkill = MemoryPackSerializer.Deserialize<UseSkillRequest>(publicPacket);
                if (useSkill is not null)
                {
                    UseSkill(admissionId, player, useSkill);
                }
                return;

            case PacketId.AttackNpcRequest:
                var attack = MemoryPackSerializer.Deserialize<AttackNpcRequest>(publicPacket);
                if (attack is not null)
                {
                    AttackNpc(admissionId, player, attack.NpcId);
                }
                return;

            case PacketId.ReviveRequest:
                Revive(player);
                return;

            case PacketId.DiscardItemRequest:
                var discard = MemoryPackSerializer.Deserialize<DiscardItemRequest>(publicPacket);
                if (discard is not null)
                {
                    DiscardItem(admissionId, player, discard, routeEpoch);
                }
                return;

            case PacketId.ChangeEquipmentRequest:
                var change = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(publicPacket);
                if (change is not null)
                {
                    ChangeEquipment(admissionId, player, change, routeEpoch);
                }
                return;

            case PacketId.ShopCommandRequest:
                var shop = MemoryPackSerializer.Deserialize<ShopCommandRequest>(publicPacket);
                if (shop is not null)
                {
                    Shop(admissionId, player, shop);
                }
                return;

            case PacketId.MailListRequest:
                MailList(admissionId, player);
                return;

            case PacketId.MailClaimRequest:
                var claim = MemoryPackSerializer.Deserialize<MailClaimRequest>(publicPacket);
                if (claim is not null)
                {
                    MailClaim(admissionId, player, claim);
                }
                return;

            case PacketId.QuestCommandRequest:
                var quest = MemoryPackSerializer.Deserialize<QuestCommandRequest>(publicPacket);
                if (quest is not null)
                {
                    Quest(admissionId, player, quest);
                }
                return;

            case PacketId.TradeCommandRequest:
                var trade = MemoryPackSerializer.Deserialize<TradeCommandRequest>(publicPacket);
                if (trade is not null)
                {
                    Trade(admissionId, player, trade);
                }
                return;

            case PacketId.ChannelChangeRequest:
                var channel = MemoryPackSerializer.Deserialize<ChannelChangeRequest>(publicPacket);
                if (channel is not null)
                {
                    ChangeChannel(player, channel.ChannelId);
                }
                return;

            default:
                return;
        }
    }

    /// <summary>DB 결과가 돌아왔을 때 그 사이 퇴장·재입장으로 다른 사람이 되지 않았는지 본다.</summary>
    private bool IsCurrent(string admissionId, PlayerState player) => _world.TryGet(admissionId, out var current) && current == player;
}
