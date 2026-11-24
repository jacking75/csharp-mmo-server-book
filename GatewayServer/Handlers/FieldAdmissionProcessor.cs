using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GatewayServer.Networking;
using GatewayServer.Redis;
using GatewayServer.Field;
using SharedProtocol;

namespace GatewayServer.Handlers;

/// <summary>
/// Field 입장의 주인. 상태(입장 중·활성·끊김·전이 중)와 작업 스레드를 들고,
/// 일은 책임별 partial 파일에 나눠 둔다.
/// </summary>
public sealed partial class FieldAdmissionProcessor : IDisposable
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
        {
            throw new InvalidOperationException("Gateway Field admission configuration is invalid.");
        }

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

    public int WorldId => _options.WorldId;
    public string GatewayInstanceId => _gatewayInstanceId;

    public bool IsActive(string sessionId, string admissionId) => _active.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    public bool IsActive(string sessionId, out string admissionId)
    {
        if (_active.TryGetValue(sessionId, out var command))
        {
            admissionId = command.AdmissionId;
            return true;
        }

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

    /// <summary>
    /// 이 세션이 지금 서 있는 맵. 입장 전이거나 이미 나갔으면 0이다.
    /// <see cref="UserManager"/>의 값이 아니라 이쪽을 보는 이유는, 포탈로 맵을 옮기면 여기만 갱신되기 때문이다.
    /// </summary>
    public int MapOf(string sessionId) => _active.TryGetValue(sessionId, out var command) ? command.User.MapId : 0;

    public bool IsCurrent(string sessionId, string admissionId) => _pending.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    // 작업 큐에 넣는 유일한 문. 가득 차서 거절되면 지표로 남긴다(거절은 호출자가 각자 응답으로 바꾼다).
    private bool TryQueue(FieldAdmissionCommand command)
    {
        if (_commands.TryAdd(command))
        {
            return true;
        }

        _metrics.WorkRejected("field admission");
        return false;
    }

    // 처리되지 않고 남은 반납 수. 종료 절차가 "저장이 끝났는가"를 이 값 하나로 판정한다.
    private bool EnqueueLeave(FieldAdmissionCommand command)
    {
        Interlocked.Increment(ref _pendingLeaves);
        if (TryQueue(command with { Kind = FieldAdmissionKind.Leave }))
        {
            return true;
        }

        Interlocked.Decrement(ref _pendingLeaves);
        return false;
    }

    private static Uri FieldUri(FieldRouteOptions route, string path) => new(new Uri(route.HttpBaseUrl), path);

    /// <summary>Field 내부 API 로 보낼 POST 요청. 내부 키와 호출자 헤더를 붙인다.</summary>
    private HttpRequestMessage CreateFieldPost<T>(Uri uri, T payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload) };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        return request;
    }

    public void Dispose()
    {
        // 네트워크 StopAsync와 DI 컨테이너 해제가 같은 인스턴스를 정리한다.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _renewTimer.Dispose();
        _commands.CompleteAdding();
        foreach (var worker in _workers)
        {
            worker.Join(TimeSpan.FromSeconds(3));
        }

        _http.Dispose();
        _commands.Dispose();
    }
}
