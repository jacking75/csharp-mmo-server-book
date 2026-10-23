using System.Collections.Concurrent;
using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using GatewayServer.Redis;
using GatewayServer.Field;
using SharedObservability;
using SharedProtocol;

namespace GatewayServer.Handlers;

/// <summary>작업 스레드가 할 일. 한 세션의 일들은 들어온 순서대로 처리된다.</summary>
public enum FieldAdmissionKind
{
    Join,
    Leave,

    /// <summary>끊겼던 세션을 이어 붙인다. 결과를 클라이언트에 알린다.</summary>
    Resume,

    /// <summary>
    /// 입장이 확정된 뒤 Field에게 "이 세션은 아무것도 모른다"고 알려 시야를 처음부터 다시 받게 한다.
    /// 클라이언트에 돌려줄 응답은 없다.
    /// </summary>
    VisionReset,
}

/// <param name="HandoverFrom">
/// 비어 있지 않으면 <b>다른 Gateway 에게서 이어받는</b> 입장이다. 그 값이 이전 주인의 이름이고,
/// Field 는 지금 주인이 그 이름과 같을 때만 주인을 바꿔 준다.
/// </param>
public sealed record FieldAdmissionCommand(string SessionId, string AdmissionId, ConnectedUser User, FieldAdmissionKind Kind, long RouteEpoch,
    string ResumeToken = "", string HandoverFrom = "");
public sealed record FieldAdmissionWorkResult(string SessionId, string AdmissionId, FieldJoinResponse Response, bool Unavailable,
    bool IsLeave = false, string ResumeToken = "");

public sealed class FieldAdmissionProcessor : IDisposable
{
    private readonly BlockingCollection<FieldAdmissionCommand> _commands;
    private readonly PacketDispatcher _dispatcher;
    private readonly ClientConnectionRegistry _connections;
    private readonly GatewayOptions _options;
    private readonly HttpClient _http;
    private readonly ILogger<FieldAdmissionProcessor> _logger;
    private readonly RedisTokenStore _tokens;
    private readonly FieldRouteTable _routes;
    // 인스턴스 맵의 자리 배정. 파티가 어디로 갔는지는 Gateway 한 대만 봐서는 알 수 없어 Redis 가 주인이다.
    private readonly InstanceStore _instances;
    // 내려갈 때 입장을 다른 Gateway 에게 넘기는 자리.
    private readonly HandoverStore _handover;
    private readonly PartyStore _parties;
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _pending = new();
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _active = new();
    // 끊겼지만 아직 돌아올 수 있는 입장. 키는 재개 토큰이다.
    private readonly ConcurrentDictionary<string, DetachedAdmission> _detached = new();
    // 맵·채널 전이가 진행 중인 세션. 떠나온 Field 의 commit 뒤 목적지 activate 전까지는 어느 Field 에도 정식으로 없다.
    private readonly ConcurrentDictionary<string, byte> _transferring = new();
    private readonly Thread[] _workers;
    private readonly string _gatewayInstanceId = Guid.NewGuid().ToString("N");
    private readonly Timer _renewTimer;
    private int _renewing;
    private int _pendingLeaves;
    private readonly TimeProvider _time;
    private readonly GatewayMetrics _metrics;
    private long _routeEpoch;
    private int _disposed;

    /// <summary>끊긴 채로 돌아오기를 기다리는 입장 하나.</summary>
    private sealed record DetachedAdmission(FieldAdmissionCommand Command, long DetachedAtTimestamp);

    public FieldAdmissionProcessor(PacketDispatcher dispatcher, ClientConnectionRegistry connections,
        IOptions<GatewayOptions> options, ILogger<FieldAdmissionProcessor> logger, RedisTokenStore tokens, FieldRouteTable routes,
        TimeProvider time, GatewayMetrics metrics, InstanceStore instances, PartyStore parties, HandoverStore handover)
    {
        _dispatcher = dispatcher;
        _connections = connections;
        _options = options.Value;
        _logger = logger;
        _tokens = tokens;
        _routes = routes;
        _time = time;
        _metrics = metrics;
        _instances = instances;
        _parties = parties;
        _handover = handover;
        if (_options.WorldId <= 0 || string.IsNullOrWhiteSpace(_options.FieldInternalKey))
            throw new InvalidOperationException("Gateway Field admission configuration is invalid.");

        _commands = new BlockingCollection<FieldAdmissionCommand>(Math.Max(1, _options.FieldAdmissionQueueCapacity));
        _metrics.ObserveWorkQueue("field admission", () => _commands.Count);
        // traceparent는 HttpClient 기본 계측이 실어 보낸다. 별도 핸들러가 필요 없다.
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.FieldAdmissionTimeoutSeconds, 1, 30)),
        };
        _workers = new Thread[Math.Max(1, _options.FieldAdmissionWorkerCount)];
        for (var i = 0; i < _workers.Length; i++)
        {
            _workers[i] = new Thread(Run) { IsBackground = true, Name = $"FieldAdmission-{i}" };
            _workers[i].Start();
        }
        _renewTimer = new Timer(_ => RenewOnce(), null,
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)),
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)));
    }

    /// <summary>
    /// 타이머 콜백은 이전 실행이 끝나기를 기다리지 않는다. Field 응답이 주기(5초)보다 늦으면 갱신이 겹쳐
    /// 같은 입장을 두 번 정리할 수 있으므로, 앞의 실행이 남아 있으면 이번 주기는 건너뛴다.
    /// </summary>
    private void RenewOnce()
    {
        if (Interlocked.Exchange(ref _renewing, 1) == 1) return;
        try { RenewActive(); MaintainDetached(); }
        finally { Volatile.Write(ref _renewing, 0); }
    }

    public int WorldId => _options.WorldId;
    public string GatewayInstanceId => _gatewayInstanceId;

    public bool IsActive(string sessionId, string admissionId) => _active.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    public bool IsActive(string sessionId, out string admissionId)
    {
        if (_active.TryGetValue(sessionId, out var command)) { admissionId = command.AdmissionId; return true; }
        admissionId = string.Empty;
        return false;
    }

    public bool TryGetActiveUser(string sessionId, string admissionId, out ConnectedUser user)
    {
        if (_active.TryGetValue(sessionId, out var command) && command.AdmissionId == admissionId)
        {
            user = command.User;
            return true;
        }
        user = null;
        return false;
    }

    public bool TryGetRoute(string sessionId, string admissionId, out FieldAdmissionCommand route)
        => _active.TryGetValue(sessionId, out route!) && route.AdmissionId == admissionId;

    /// <summary>
    /// Field가 이 세션으로 보낸 패킷을 내보내도 되는가.
    ///
    /// 활성 세션만 통과시킨다. 클라이언트는 입장 응답을 받기 전에는 자기가 어느 맵의 어디에 있는지도
    /// 모르므로, 그보다 먼저 도착한 월드 상태는 읽을 방법이 없다. 그래서 순서를 지킨다.
    ///
    /// 그 사이에 Field가 만든 시야는 내보내지 않지만 잃어버리지도 않는다 — 입장이 확정되면 Gateway가
    /// <see cref="FieldAdmissionKind.VisionReset"/>으로 Field에게 처음부터 다시 보내라고 알린다.
    /// </summary>
    public bool TryGetDeliveryRoute(string sessionId, string admissionId, out FieldAdmissionCommand route)
        => _active.TryGetValue(sessionId, out route!) && route.AdmissionId == admissionId;

    /// <summary>이 채널의 Field 링크가 끊겼다. 그 채널에 서 있던 사람만 정리한다.</summary>
    public void CloseChannel(int mapId, int channelId)
    {
        foreach (var entry in _active.Where(entry => entry.Value.User.MapId == mapId && entry.Value.User.ChannelId == channelId).ToArray())
        {
            _active.TryRemove(entry.Key, out _);
            _tokens.Release(entry.Value.User.AccountId, entry.Value.User.AccountOwnerToken);
            _connections.Close(entry.Key);
        }
        // 채널이 통째로 사라졌으면 돌아올 자리도 없다. 붙잡아 둔 입장을 놓아 준다.
        foreach (var entry in _detached.Where(entry => entry.Value.Command.User.MapId == mapId && entry.Value.Command.User.ChannelId == channelId).ToArray())
            if (_detached.TryRemove(entry.Key, out var detached)) ReleaseDetached(detached.Command);
    }

    public void Begin(string sessionId, ConnectedUser user)
    {
        if (user is null) return;
        // 로그아웃한 자리가 인스턴스 맵이면 다시 들어올 때도 자리를 배정받아야 한다.
        // 자리가 하나도 없으면 입장을 시작하지 않는다 — 시작해 봐야 Field 가 채널 불일치로 거절한다.
        var channelId = ResolveChannel(user.MapId, user);
        if (channelId == 0)
        {
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, string.Empty, new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full }, false)));
            return;
        }
        user = user with { ChannelId = channelId };
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
        if (!_pending.TryAdd(sessionId, command) || !TryQueue(command))
        {
            _pending.TryRemove(sessionId, out _);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, command.AdmissionId, new FieldJoinResponse(), true)));
        }
    }

    /// <summary>
    /// 연결이 끊겼다. 입장까지 마친 세션은 바로 내보내지 않고 잠시 붙잡아 둔다.
    ///
    /// 지하철·엘리베이터에서 끊긴 것과 게임을 그만둔 것을 서버는 구분할 수 없다. 그래서 캐릭터를
    /// <see cref="GatewayOptions.ResumeGraceSeconds"/> 동안 월드에 남겨 두고, 그 안에 재개 토큰을 들고
    /// 돌아오면 로그인부터 다시 하지 않아도 되게 한다. 그동안 Field lease와 Redis 계정 락을 계속 갱신해
    /// 남이 이 계정으로 들어오지 못하게 막는다.
    ///
    /// 아직 입장 중이던(pending) 세션은 붙잡을 상태가 없으므로 예전대로 바로 정리한다.
    /// </summary>
    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var pending)) { EnqueueLeave(pending); return; }
        if (!_active.TryRemove(sessionId, out var command)) return;
        if (_options.ResumeGraceSeconds <= 0 || command.ResumeToken.Length == 0)
        {
            EnqueueLeave(command);
            return;
        }
        _detached[command.ResumeToken] = new DetachedAdmission(command, _time.GetTimestamp());
    }

    /// <summary>
    /// 재개 토큰을 들고 돌아온 클라이언트에게 원래 입장을 돌려준다.
    /// 실제 재결합(Field의 세션 ID 교체)은 작업 스레드가 하고, 결과는 입장 때와 같은 경로로 돌아온다.
    /// </summary>
    public bool TryBeginResume(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        if (string.IsNullOrEmpty(resumeToken)) return false;
        // 내가 붙잡고 있던 것이 아니면, 내려간 Gateway 가 남긴 기록을 집어 이어받는다.
        if (!_detached.TryRemove(resumeToken, out var detached)) return TryBeginHandover(sessionId, accountId, resumeToken, out user);
        if (detached.Command.User.AccountId != accountId)
        {
            // 남의 토큰이다. 원래 주인의 자리는 그대로 둔다.
            _detached[resumeToken] = detached;
            return false;
        }

        var resumed = detached.Command with { SessionId = sessionId, Kind = FieldAdmissionKind.Resume };
        if (!_pending.TryAdd(sessionId, resumed) || !TryQueue(resumed))
        {
            _pending.TryRemove(sessionId, out _);
            _detached[resumeToken] = detached;
            return false;
        }
        user = resumed.User;
        return true;
    }

    /// <summary>
    /// 내려간 Gateway 가 남긴 입장을 이어받는다.
    ///
    /// 기록은 한 번만 집힌다(GETDEL). 그래서 같은 재개 토큰으로 두 Gateway 가 동시에 들어와도
    /// 한쪽만 이어받고 나머지는 평범한 "재개 거절"이 된다.
    /// </summary>
    private bool TryBeginHandover(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        var record = _handover.Take(_options.WorldId, resumeToken);
        if (record is null || record.AccountId != accountId || record.WorldId != _options.WorldId) return false;

        var taken = new ConnectedUser(record.AccountId, record.CharacterId, record.NickName, record.WorldId,
            record.ChannelId, record.MapId, record.AccountOwnerToken);
        var command = new FieldAdmissionCommand(sessionId, record.AdmissionId, taken, FieldAdmissionKind.Resume,
            record.RouteEpoch, resumeToken, record.PreviousGatewayInstanceId);
        if (!_pending.TryAdd(sessionId, command) || !TryQueue(command))
        {
            _pending.TryRemove(sessionId, out _);
            return false;
        }

        _logger.LogInformation("Gateway handover accepted. Account={AccountId} Character={CharacterId} From={PreviousGateway}",
            record.AccountId, record.CharacterId, record.PreviousGatewayInstanceId);
        user = taken;
        return true;
    }

    public bool BeginLeave(string sessionId)
    {
        if (!_active.TryRemove(sessionId, out var command)) return false;
        return EnqueueLeave(command);
    }

    /// <summary>
    /// 종료 절차. 접속자에게 안내를 보내고, 입장을 Field에 반납한 뒤 처리가 끝날 때까지 기다린다.
    ///
    /// 반납(<see cref="FieldAdmissionKind.Leave"/>)은 Field의 <c>/internal/field/leave</c>를 부르고,
    /// 그 안에서 캐릭터가 저장되고 writer lease가 풀린다. 그래서 여기서 기다리지 않고 프로세스를 내리면
    /// 저장이 끝나기 전에 작업 스레드가 죽는다 — 기다리는 것이 이 메서드의 요점이다.
    /// </summary>
    /// <param name="notify">
    /// 접속자 한 명에게 안내 패킷을 보낸다. 두 번째 인자가 true 이면 "다른 Gateway 로 다시 붙어라"이고,
    /// false 이면 예전과 같은 "서버가 내려간다"이다. 실제 전송은 Gateway 쪽이 한다.
    /// </param>
    public async Task DrainAsync(Action<string, bool> notify, CancellationToken token)
    {
        var drained = 0;
        var handedOver = new List<FieldAdmissionCommand>();

        foreach (var sessionId in _active.Keys.ToArray())
        {
            if (!_active.TryRemove(sessionId, out var command)) continue;
            // 이어받을 수 있으면 캐릭터를 월드에 그대로 둔 채 넘긴다. 저장도 재입장도 없다.
            if (TrySaveHandover(command))
            {
                notify(sessionId, true);
                _connections.Close(sessionId);
                handedOver.Add(command);
                continue;
            }

            notify(sessionId, false);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }

        // 끊긴 채 돌아오기를 기다리던 입장도 같이 넘긴다. 알릴 상대가 없을 뿐 사정은 같다.
        foreach (var resumeToken in _detached.Keys.ToArray())
        {
            if (!_detached.TryRemove(resumeToken, out var detached)) continue;
            if (TrySaveHandover(detached.Command)) handedOver.Add(detached.Command);
            else ReleaseDetached(detached.Command);
        }

        drained += await WaitForHandoverAsync(handedOver, token);

        while (Volatile.Read(ref _pendingLeaves) > 0 && !token.IsCancellationRequested) await Task.Delay(50, token);
        _logger.LogInformation("Gateway admissions drained. Sessions={Count} HandedOver={HandedOver} Remaining={Remaining}",
            drained, handedOver.Count, Volatile.Read(ref _pendingLeaves));
    }

    /// <summary>이 입장을 다른 Gateway 가 이어받을 수 있게 Redis 에 남긴다.</summary>
    private bool TrySaveHandover(FieldAdmissionCommand command)
        => _options.ResumeGraceSeconds > 0 && command.ResumeToken.Length > 0
        && _handover.Save(_options.WorldId, command.ResumeToken, new HandoverRecord
        {
            AccountId = command.User.AccountId,
            CharacterId = command.User.CharacterId,
            NickName = command.User.NickName,
            WorldId = command.User.WorldId,
            ChannelId = command.User.ChannelId,
            MapId = command.User.MapId,
            AdmissionId = command.AdmissionId,
            RouteEpoch = command.RouteEpoch,
            AccountOwnerToken = command.User.AccountOwnerToken,
            PreviousGatewayInstanceId = _gatewayInstanceId,
        });

    /// <summary>
    /// 넘긴 입장이 실제로 이어받힐 때까지 lease 를 계속 밀어 준다.
    ///
    /// 이것이 없으면 종료하는 순간 갱신이 멈추고, Field 가 lease 시한(기본 15초) 뒤에 캐릭터를 걷어간다 —
    /// 기록만 남고 이어받을 것이 없어진다. 이어받힌 입장은 <b>갱신이 거절되는 것</b>으로 알아차린다.
    /// Field 가 주인을 바꿨으므로 옛 주인의 갱신은 그때부터 통하지 않는다.
    ///
    /// 시한 안에 아무도 집어 가지 않은 것은 기록을 지우고 예전처럼 정식으로 내보낸다 —
    /// 그러지 않으면 캐릭터가 저장되지 않은 채로 남는다.
    /// </summary>
    private async Task<int> WaitForHandoverAsync(List<FieldAdmissionCommand> handedOver, CancellationToken token)
    {
        var deadline = _time.GetTimestamp();
        var wait = TimeSpan.FromSeconds(Math.Clamp(_options.HandoverWaitSeconds, 0, 30));
        while (handedOver.Count > 0 && _time.GetElapsedTime(deadline) < wait && !token.IsCancellationRequested)
        {
            await Task.Delay(250, token);
            handedOver.RemoveAll(command =>
            {
                if (RenewOne(command) && _tokens.Renew(command.User.AccountId, command.User.AccountOwnerToken)) return false;
                _logger.LogInformation("Admission taken over by another Gateway. Character={CharacterId}", command.User.CharacterId);
                return true;
            });
        }

        var drained = 0;
        foreach (var command in handedOver)
        {
            _handover.Discard(_options.WorldId, command.ResumeToken);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }
        return drained;
    }

    // 작업 큐에 넣는 유일한 문. 가득 차서 거절되면 지표로 남긴다(거절은 호출자가 각자 응답으로 바꾼다).
    private bool TryQueue(FieldAdmissionCommand command)
    {
        if (_commands.TryAdd(command)) return true;
        _metrics.WorkRejected("field admission");
        return false;
    }

    // 처리되지 않고 남은 반납 수. 종료 절차가 "저장이 끝났는가"를 이 값 하나로 판정한다.
    private bool EnqueueLeave(FieldAdmissionCommand command)
    {
        Interlocked.Increment(ref _pendingLeaves);
        if (TryQueue(command with { Kind = FieldAdmissionKind.Leave })) return true;
        Interlocked.Decrement(ref _pendingLeaves);
        return false;
    }

    /// <summary>
    /// 운영 명령으로 이 계정을 끊는다. 입장까지 마친 세션만 대상이다 — 아직 입장 중인 세션은
    /// 잠시 뒤 어차피 정리되고, 그 사이에 끊으면 Field에 반쯤 만들어진 입장이 남는다.
    /// </summary>
    public bool Kick(long accountId, Action<string> notify)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.AccountId == accountId);
        if (target.Key is null) return false;
        notify(target.Key);
        if (!BeginLeave(target.Key)) return false;
        _connections.Close(target.Key);
        return true;
    }

    /// <summary>
    /// 운영 명령으로 캐릭터를 옮긴다. 같은 맵 안에서만 옮긴다 —
    /// 맵을 넘는 이동은 전이 절차(prepare/commit/activate) 전체를 타야 하고, 그것은 포탈이 하는 일이다.
    /// </summary>
    public bool Teleport(long characterId, int mapId, float x, float y)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.CharacterId == characterId);
        if (target.Key is null || target.Value.User.MapId != mapId || !_routes.TryGet(mapId, target.Value.User.ChannelId, out var route)) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/teleport"))
            {
                Content = JsonContent.Create(new FieldTeleportRequest
                {
                    GatewayInstanceId = _gatewayInstanceId, AdmissionId = target.Value.AdmissionId, MapId = mapId, X = x, Y = y,
                }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Ops teleport failed. Character={CharacterId} Map={MapId}", characterId, mapId);
            return false;
        }
    }

    /// <summary>
    /// Field가 들고 있는 이 캐릭터의 사본을 DB에서 다시 읽게 한다.
    /// 접속 중이 아니면 할 일이 없다 — 다음 입장에서 어차피 DB를 읽는다.
    /// </summary>
    public bool RefreshCharacter(long characterId)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.CharacterId == characterId);
        if (target.Key is null || !_routes.TryGet(target.Value.User.MapId, target.Value.User.ChannelId, out var route)) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/refresh"))
            {
                Content = JsonContent.Create(new FieldRefreshRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionId = target.Value.AdmissionId }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Ops refresh failed. Character={CharacterId}", characterId);
            return false;
        }
    }

    /// <summary>
    /// 이 세션이 지금 서 있는 맵. 입장 전이거나 이미 나갔으면 0이다.
    /// <see cref="UserManager"/>의 값이 아니라 이쪽을 보는 이유는, 포탈로 맵을 옮기면 여기만 갱신되기 때문이다.
    /// </summary>
    public int MapOf(string sessionId) => _active.TryGetValue(sessionId, out var command) ? command.User.MapId : 0;

    /// <summary>
    /// 이 세션의 캐릭터와 경험치를 나눌 사람들을 Field에 밀어 넣는다.
    /// Field는 Redis를 보지 않으므로, 파티가 바뀌었다는 사실이 Field에 닿는 길은 이것뿐이다.
    /// </summary>
    public bool PushPartyMembers(string sessionId, IReadOnlyList<long> memberCharacterIds)
    {
        if (!_active.TryGetValue(sessionId, out var command)) return false;
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/party"))
            {
                Content = JsonContent.Create(new FieldPartyRequest
                {
                    GatewayInstanceId = _gatewayInstanceId,
                    AdmissionId = command.AdmissionId,
                    MemberCharacterIds = [.. memberCharacterIds],
                }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Party member push failed. Session={SessionId}", sessionId);
            return false;
        }
    }

    public bool IsCurrent(string sessionId, string admissionId) => _pending.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    /// <summary>
    /// 입장 절차가 끝났다. pending에서 빼기 전에 active에 먼저 넣는다 —
    /// 순서를 반대로 하면 두 곳 어디에도 없는 찰나가 생기고, 그 사이에 도착한 Field 패킷이 버려진다.
    /// 시야 Enter를 한 번 잃으면 Field는 "이미 보냈다"고 기억하므로 그 엔티티는 다시 오지 않는다.
    /// </summary>
    /// <summary>
    /// 입장 절차가 끝났고 클라이언트도 입장 응답을 받았다. 이제부터 Field가 보내는 월드 상태를 내보낸다.
    ///
    /// pending에서 빼기 전에 active에 먼저 넣는다 — 순서를 반대로 하면 두 곳 어디에도 없는 찰나가 생긴다.
    /// 그리고 Field에게 시야를 처음부터 다시 보내라고 알린다. 입장 절차가 끝나기 전에 Field가 만든 시야는
    /// 내보내지 않고 버렸으므로, 이 한 번의 요청이 그 공백을 메운다.
    /// </summary>
    public void Activate(string sessionId, string admissionId)
    {
        if (!_pending.TryGetValue(sessionId, out var command) || command.AdmissionId != admissionId) return;
        _active.TryAdd(sessionId, command);
        _pending.TryRemove(sessionId, out _);
        // 접속 표시는 여기서 바로 건다. 갱신 주기(기본 5초)를 기다리면 그동안 이 사람은
        // 다른 Gateway 에게 "접속 중이 아님"으로 보이고, 파티 초대나 친구 목록이 그를 놓친다.
        _tokens.MarkOnline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
        TryQueue(command with { Kind = FieldAdmissionKind.VisionReset });
    }

    /// <summary>
    /// 이 사람이 그 맵에서 서야 할 채널. 자리가 없으면 0이다.
    ///
    /// 보통 맵은 채널이 그대로 이어진다 — 1채널 마을에서 나오면 1채널 들판이다.
    /// 인스턴스 맵만 규칙이 다르다. 파티가 주인이고, 같은 주인은 늘 같은 자리로 돌아간다.
    /// </summary>
    private int ResolveChannel(int mapId, ConnectedUser user)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(mapId)) return user.ChannelId;
        var partyId = _parties.Find(_options.WorldId, user.CharacterId)?.PartyId ?? string.Empty;
        return _instances.Acquire(_options.WorldId, mapId, InstanceStore.OwnerOf(partyId, user.CharacterId), user.CharacterId, _routes.ChannelsOf(mapId));
    }

    /// <summary>인스턴스 맵에 서 있는 동안 자리를 계속 붙잡는다. 갱신이 멈추면 TTL 이 지나 자리가 풀린다.</summary>
    private void RefreshInstanceSlot(ConnectedUser user)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(user.MapId)) return;
        var partyId = _parties.Find(_options.WorldId, user.CharacterId)?.PartyId ?? string.Empty;
        _instances.Refresh(_options.WorldId, user.MapId, user.ChannelId, InstanceStore.OwnerOf(partyId, user.CharacterId));
    }

    /// <summary>
    /// 인스턴스 맵에서 이 사람이 빠졌다. 마지막 한 명이면 자리가 곧바로 풀린다.
    ///
    /// 나가는 길이 여럿이라 부르는 자리도 여럿이다 — 정식 퇴장·정상 종료·강퇴는 <see cref="Leave"/> 가,
    /// 다른 맵으로 넘어가는 것은 <see cref="TransferAsync"/> 가 부른다. 끊긴 채 붙잡아 둔 입장은
    /// 아직 나간 것이 아니므로 여기를 부르지 않는다 — 그쪽은 계속 자리를 붙잡는다.
    /// </summary>
    private void ReleaseInstanceSlot(ConnectedUser user, int mapId, int channelId)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(mapId)) return;
        var partyId = _parties.Find(_options.WorldId, user.CharacterId)?.PartyId ?? string.Empty;
        _instances.Release(_options.WorldId, mapId, channelId, InstanceStore.OwnerOf(partyId, user.CharacterId), user.CharacterId);
    }

    public async Task TransferAsync(FieldTransferRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.TransferId, "N", out _) || !_active.TryGetValue(request.SessionId, out var current)
            || current.AdmissionId != request.AdmissionId || current.RouteEpoch != request.RouteEpoch || current.User.MapId != request.SourceMapId
            || !_routes.TryGet(request.SourceMapId, current.User.ChannelId, out var source)) return;
        if (!_transferring.TryAdd(request.SessionId, 0)) return;
        try { await TransferAsync(request, current, source, token); }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // 어느 단계에서 던졌든 출발 Field 는 이 사람을 "전이 중"으로 붙잡고 있을 수 있다. 풀어 주지 않으면 재접속 전까지 움직이지 못한다.
            // 이미 commit 이 끝났다면 취소는 대상이 없어 아무 일도 하지 않는다. 취소 자체의 실패는 원래 예외를 가리지 않는다.
            try { await CancelSourceTransferAsync(request, current, source, CancellationToken.None); } catch (Exception) { }
            throw;
        }
        finally { _transferring.TryRemove(request.SessionId, out _); }
    }

    private Task<bool> CancelSourceTransferAsync(FieldTransferRequest request, FieldAdmissionCommand current, FieldRouteOptions source, CancellationToken token)
        => PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"),
            new FieldTransferCommitRequest { TransferId = request.TransferId, GatewayInstanceId = _gatewayInstanceId, SessionId = request.SessionId, AdmissionId = request.AdmissionId, RouteEpoch = current.RouteEpoch, TargetMapId = request.TargetMapId, TargetX = request.TargetX, TargetY = request.TargetY },
            token);

    private async Task TransferAsync(FieldTransferRequest request, FieldAdmissionCommand current, FieldRouteOptions source, CancellationToken token)
    {
        // 사람이 채널을 골랐으면 그 번호를 그대로 쓴다. 그러지 않았으면 맵 종류가 정한다 —
        // 보통 맵은 지금 채널을 그대로 따라가고, 인스턴스 맵은 파티 단위로 빈 자리를 배정받는다.
        var chosenChannel = request.TargetChannelId > 0;
        var targetChannelId = chosenChannel ? request.TargetChannelId : ResolveChannel(request.TargetMapId, current.User);
        if (targetChannelId == 0 || !_routes.TryGet(request.TargetMapId, targetChannelId, out var target))
        {
            // 사람이 고른 채널이 없으면 그 사실을 알려야 한다(ReplyChannelChange 가 취소도 함께 보낸다).
            // 포털은 알릴 상대가 없으므로 출발 Field 의 전이 중 표시만 푼다. 도착 Field 가 돌아오면 다음 틱에 다시 시도된다.
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.ChannelNotFound, current.User.ChannelId, request.SourceMapId, current);
            else
            {
                _logger.LogWarning("Portal target has no Field. Session={SessionId} Map={SourceMapId}->{TargetMapId}", request.SessionId, request.SourceMapId, request.TargetMapId);
                await CancelSourceTransferAsync(request, current, source, token);
            }
            return;
        }

        // prepare/commit/activate 3회 호출을 하나의 요청으로 묶는다.
        using var activity = GatewayTracing.Source.StartActivity("field transfer", ActivityKind.Server);
        var transfer = new FieldTransferCommitRequest
        {
            TransferId = request.TransferId, GatewayInstanceId = _gatewayInstanceId, SessionId = request.SessionId, AdmissionId = request.AdmissionId,
            RouteEpoch = Interlocked.Increment(ref _routeEpoch), TargetMapId = request.TargetMapId, TargetX = request.TargetX, TargetY = request.TargetY,
            AccountId = current.User.AccountId, CharacterId = current.User.CharacterId, NickName = current.User.NickName, WorldId = current.User.WorldId, ChannelId = targetChannelId,
        };
        var sourceTransfer = new FieldTransferCommitRequest { TransferId = transfer.TransferId, GatewayInstanceId = transfer.GatewayInstanceId, SessionId = transfer.SessionId, AdmissionId = transfer.AdmissionId, RouteEpoch = current.RouteEpoch, TargetMapId = transfer.TargetMapId, TargetX = transfer.TargetX, TargetY = transfer.TargetY };
        if (!await PostOkAsync(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/prepare"), new FieldTransferPrepareRequest { TransferId = request.TransferId, WorldId = current.User.WorldId, TargetMapId = request.TargetMapId, TargetChannelId = targetChannelId }, token))
        {
            await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"), sourceTransfer, token);
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            return;
        }
        if (!await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/commit"), sourceTransfer, token))
        {
            // 원래 Field 가 아직 이 사람을 "전이 중"으로 붙잡고 있을 수 있다. 풀어 주지 않으면 재접속 전까지 움직이지 못한다.
            // 이미 저장·퇴장까지 끝난 뒤 응답만 잃은 경우라면 취소는 대상이 없어 아무 일도 하지 않는다.
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            else await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"), sourceTransfer, token);
            return;
        }
        var activated = await PostAsync<FieldJoinResponse>(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/activate"), transfer, token);
        if (activated is not { Result: 0 } || activated.MapId != request.TargetMapId) { _active.TryRemove(request.SessionId, out _); _connections.Close(request.SessionId); return; }
        var moved = current with { User = current.User with { MapId = request.TargetMapId, ChannelId = targetChannelId }, RouteEpoch = transfer.RouteEpoch };
        if (!_active.TryUpdate(request.SessionId, moved, current)) return;
        // 떠나온 맵이 인스턴스였으면 그 자리에서 빠진 것이다. 목적지 자리는 ResolveChannel 이 이미 잡았다.
        ReleaseInstanceSlot(current.User, request.SourceMapId, current.User.ChannelId);
        // 채널을 고른 쪽에는 결과를 먼저 알린다. 그다음 오는 MapChanged 가 실제 도착지다.
        if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.None, targetChannelId, request.TargetMapId, moved);
        var changed = MemoryPack.MemoryPackSerializer.Serialize(new MapChanged { MapId = activated.MapId, MapDataVersion = SharedWorld.MapCatalog.MapDataVersion, RouteEpoch = transfer.RouteEpoch, SpawnX = activated.SpawnX, SpawnY = activated.SpawnY, ChannelId = targetChannelId });
        PacketHeader.Write(changed, PacketId.MapChanged);
        _connections.Send(request.SessionId, changed);
    }

    /// <summary>
    /// 채널 변경의 결과를 클라이언트에 알린다. 전이가 실패해 원래 자리에 남은 경우에는
    /// 그 Field 가 이 사람을 아직 "전이 중"으로 붙잡고 있으므로 함께 풀어 준다 —
    /// 풀지 않으면 이동도 전투도 막힌 채로 남는다.
    /// </summary>
    private void ReplyChannelChange(string sessionId, ChannelChangeResult result, int channelId, int mapId, FieldAdmissionCommand command)
    {
        if (result != ChannelChangeResult.None && _routes.TryGet(mapId, command.User.ChannelId, out var route))
            PostOkAsync(new Uri(new Uri(route.HttpBaseUrl), "internal/field/transfer/cancel"),
                new FieldTransferCommitRequest { TransferId = Guid.NewGuid().ToString("N"), GatewayInstanceId = _gatewayInstanceId, SessionId = sessionId, AdmissionId = command.AdmissionId, RouteEpoch = command.RouteEpoch },
                CancellationToken.None).Observe(_logger, "field transfer cancellation");
        var data = MemoryPack.MemoryPackSerializer.Serialize(new ChannelChangeResponse { Result = (short)result, ChannelId = channelId });
        PacketHeader.Write(data, PacketId.ChannelChangeResponse);
        _connections.Send(sessionId, data);
    }

    private void Run()
    {
        foreach (var command in _commands.GetConsumingEnumerable())
        {
            // Gateway는 TCP로 들어오므로 여기가 추적의 시작점이다. Field·DBWorker의 span과 로그가 이 TraceId로 이어진다.
            using var activity = GatewayTracing.Source.StartActivity("field admission", ActivityKind.Server);
            try
            {
                if (command.Kind == FieldAdmissionKind.Leave)
                {
                    try
                    {
                        Leave(command);
                        _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
                        _tokens.MarkOffline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
                        _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldLeaveResult, command.SessionId,
                            new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), false, true)));
                    }
                    finally { Interlocked.Decrement(ref _pendingLeaves); }
                    continue;
                }
                if (command.Kind == FieldAdmissionKind.VisionReset)
                {
                    // 클라이언트에 돌려줄 응답은 없다. 다만 조용히 넘기면 화면이 빈 채로 남으므로 로그는 남긴다.
                    var reset = Resume(command);
                    if (reset.Result != (int)FieldAdmissionResult.None)
                        _logger.LogWarning("Field vision reset failed. AdmissionId={AdmissionId} Result={Result}", command.AdmissionId, reset.Result);
                    continue;
                }

                var response = command.Kind != FieldAdmissionKind.Resume ? Join(command)
                    : command.HandoverFrom.Length > 0 ? Handover(command) : Resume(command);
                if (command.Kind == FieldAdmissionKind.Resume) _metrics.SessionResumed(response.Result == (int)FieldAdmissionResult.None);
                // 이 줄이 상관 추적의 시작점이다. Field·DBWorker의 요청 로그가 같은 상관 ID로 뒤를 잇는다.
                _logger.LogInformation("Field admission requested. AccountId={AccountId} CharacterId={CharacterId} AdmissionId={AdmissionId} Kind={Kind} Result={Result}",
                    command.User.AccountId, command.User.CharacterId, command.AdmissionId, command.Kind, response.Result);
                _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, response, false, false, command.ResumeToken)));
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field admission request failed. Session={SessionId} Kind={Kind}", command.SessionId, command.Kind);
                if (command.Kind == FieldAdmissionKind.VisionReset) continue;
                // Leave 분기는 자기 finally에서 이미 세었다. 여기서 또 빼면 음수가 된다.
                var isLeave = command.Kind == FieldAdmissionKind.Leave;
                _dispatcher.Enqueue(NetworkPacket.Internal(isLeave ? InternalPacketId.FieldLeaveResult : InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), true, isLeave)));
            }
        }
    }

    private FieldJoinResponse Join(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/join"))
        {
            Content = JsonContent.Create(new FieldJoinRequest
            {
                GatewayInstanceId = _gatewayInstanceId, SessionId = command.SessionId, AdmissionId = command.AdmissionId,
                AccountId = command.User.AccountId, CharacterId = command.User.CharacterId,
                NickName = command.User.NickName, WorldId = command.User.WorldId, ChannelId = command.User.ChannelId,
                MapId = command.User.MapId, AccountAdmissionId = command.AdmissionId, RouteEpoch = command.RouteEpoch,
            }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field join was rejected.");
        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field join response was invalid.");
    }

    /// <summary>Field에게 이 입장의 세션 ID가 바뀌었다고 알린다. 캐릭터는 그동안 월드에 그대로 있었다.</summary>
    private FieldJoinResponse Resume(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/resume"))
        {
            Content = JsonContent.Create(new FieldResumeRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = command.AdmissionId,
                SessionId = command.SessionId,
            }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest };
        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field resume response was invalid.");
    }

    /// <summary>Field 에게 이 입장의 주인이 나로 바뀌었다고 알린다. 캐릭터는 월드에 그대로 있었다.</summary>
    private FieldJoinResponse Handover(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/handover"))
        {
            Content = JsonContent.Create(new FieldHandoverRequest
            {
                PreviousGatewayInstanceId = command.HandoverFrom,
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = command.AdmissionId,
                SessionId = command.SessionId,
            }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest };
        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field handover response was invalid.");
    }

    private void Leave(FieldAdmissionCommand command)
    {
        // 자리를 먼저 반납한다. Field 가 대답하지 못해도 이 사람이 나간 것은 사실이라,
        // 반납을 응답에 매달면 Field 가 흔들릴 때마다 자리가 TTL 까지 잠긴다.
        ReleaseInstanceSlot(command.User, command.User.MapId, command.User.ChannelId);
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return;
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/leave"))
        {
            Content = JsonContent.Create(new FieldLeaveRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionId = command.AdmissionId }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field leave was rejected.");
    }

    private void RenewActive()
    {
        // 5초 주기라 표본 비용이 문제되지 않는다. 갱신 실패를 로그에서 이어 읽으려면 상관 ID가 있어야 한다.
        using var activity = GatewayTracing.Source.StartActivity("field renew", ActivityKind.Internal);
        var active = _active.ToArray();
        if (active.Length == 0) return;
        foreach (var group in active.Chunk(200))
        {
            // 맵·채널마다 담당 Field 가 다르다. 한 Field 의 실패가 다른 Field 접속자에게 번지지 않게 묶음별로 따로 처리한다.
            foreach (var routeGroup in group.GroupBy(item => (item.Value.User.MapId, item.Value.User.ChannelId)))
            {
                try { RenewRouteGroup(routeGroup); }
                catch (Exception exception)
                {
                    // 일시 장애일 수 있으니 끊지 않는다. 계속 실패하면 Field 쪽 lease 가 만료되고 다음 갱신이 "없음"을 받아 정리된다.
                    _logger.LogWarning(exception, "Field lease renewal failed. MapId={MapId} ChannelId={ChannelId}", routeGroup.Key.MapId, routeGroup.Key.ChannelId);
                }
            }
        }
    }

    private void RenewRouteGroup(IGrouping<(int MapId, int ChannelId), KeyValuePair<string, FieldAdmissionCommand>> routeGroup)
    {
        if (!_routes.TryGet(routeGroup.Key.MapId, routeGroup.Key.ChannelId, out var route)) { Close(routeGroup); return; }
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/renew"))
        {
            Content = JsonContent.Create(new FieldRenewRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionIds = routeGroup.Select(item => item.Value.AdmissionId).ToList(),
            }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) { Close(routeGroup); return; }
        var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
        var requested = routeGroup.Select(item => item.Value.AdmissionId).ToHashSet();
        if (result is null || result.Result != 0 || !requested.SetEquals(result.RenewedAdmissionIds.Concat(result.MissingAdmissionIds))
            || result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any()) { Close(routeGroup); return; }
        foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;
            _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
            _connections.Close(item.Key);
        }
        foreach (var item in routeGroup.Where(item => result.RenewedAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            if (!_tokens.Renew(item.Value.User.AccountId, item.Value.User.AccountOwnerToken))
            {
                _active.TryRemove(item.Key, out _);
                _connections.Close(item.Key);
                continue;
            }
            // 접속 표시도 같은 주기로 밀어 넣는다. Gateway가 죽으면 TTL이 지나 저절로 사라진다.
            _tokens.MarkOnline(_options.WorldId, item.Value.User.AccountId, item.Value.User.CharacterId, item.Value.User.NickName);
            RefreshInstanceSlot(item.Value.User);
        }
    }

    /// <summary>
    /// 붙잡아 둔 입장의 수명을 관리한다. 유예 시간이 지났거나 lease 갱신이 실패하면 정식으로 내보낸다.
    /// 갱신을 멈추면 Field가 15초 뒤 캐릭터를 걷어가므로, 돌아올 자리를 지키려면 여기서 계속 갱신해야 한다.
    /// </summary>
    private void MaintainDetached()
    {
        if (_detached.IsEmpty) return;
        var grace = TimeSpan.FromSeconds(_options.ResumeGraceSeconds);
        foreach (var (token, entry) in _detached.ToArray())
        {
            var expired = _time.GetElapsedTime(entry.DetachedAtTimestamp) >= grace;
            if (!expired && RenewOne(entry.Command) && _tokens.Renew(entry.Command.User.AccountId, entry.Command.User.AccountOwnerToken))
            {
                // 돌아올 자리를 지키려면 인스턴스 자리도 함께 붙잡아야 한다.
                RefreshInstanceSlot(entry.Command.User);
                continue;
            }
            if (_detached.TryRemove(token, out var dropped)) ReleaseDetached(dropped.Command);
        }
    }

    private bool RenewOne(FieldAdmissionCommand command)
    {
        try
        {
            if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return false;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/renew"))
            {
                Content = JsonContent.Create(new FieldRenewRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionIds = [command.AdmissionId] }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = _http.Send(request);
            if (!response.IsSuccessStatusCode) return false;
            var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
            return result is { Result: 0 } && result.RenewedAdmissionIds.Contains(command.AdmissionId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Detached admission renewal failed. Admission={AdmissionId}", command.AdmissionId);
            return false;
        }
    }

    private void ReleaseDetached(FieldAdmissionCommand command)
    {
        try { Leave(command); }
        catch (Exception exception) { _logger.LogWarning(exception, "Detached admission leave failed. Admission={AdmissionId}", command.AdmissionId); }
        _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
    }

    private async Task<bool> PostOkAsync(Uri uri, object payload, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload) };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode;
    }

    private async Task<T> PostAsync<T>(Uri uri, object payload, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload) };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) : default;
    }

    private void Close(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> commands)
    {
        foreach (var command in commands)
        {
            _active.TryRemove(command.Key, out _);
            _tokens.Release(command.Value.User.AccountId, command.Value.User.AccountOwnerToken);
            _tokens.MarkOffline(_options.WorldId, command.Value.User.AccountId, command.Value.User.CharacterId, command.Value.User.NickName);
            _connections.Close(command.Key);
        }
    }

    public void Dispose()
    {
        // 네트워크 StopAsync와 DI 컨테이너 해제가 같은 인스턴스를 정리한다.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _renewTimer.Dispose();
        _commands.CompleteAdding();
        foreach (var worker in _workers) worker.Join(TimeSpan.FromSeconds(3));
        _http.Dispose();
        _commands.Dispose();
    }
}
