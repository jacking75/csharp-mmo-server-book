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
using SharedProtocol;

namespace GatewayServer.Handlers;

public sealed record FieldAdmissionCommand(string SessionId, string AdmissionId, ConnectedUser User, bool IsLeave, long RouteEpoch);
public sealed record FieldAdmissionWorkResult(string SessionId, string AdmissionId, FieldJoinResponse Response, bool Unavailable, bool IsLeave = false);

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
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _pending = new();
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _active = new();
    private readonly Thread[] _workers;
    private readonly string _gatewayInstanceId = Guid.NewGuid().ToString("N");
    private readonly Timer _renewTimer;
    private long _routeEpoch;

    public FieldAdmissionProcessor(PacketDispatcher dispatcher, ClientConnectionRegistry connections,
        IOptions<GatewayOptions> options, ILogger<FieldAdmissionProcessor> logger, RedisTokenStore tokens, FieldRouteTable routes)
    {
        _dispatcher = dispatcher;
        _connections = connections;
        _options = options.Value;
        _logger = logger;
        _tokens = tokens;
        _routes = routes;
        if (_options.WorldId <= 0 || string.IsNullOrWhiteSpace(_options.FieldInternalKey))
            throw new InvalidOperationException("Gateway Field admission configuration is invalid.");

        _commands = new BlockingCollection<FieldAdmissionCommand>(Math.Max(1, _options.FieldAdmissionQueueCapacity));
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
        _renewTimer = new Timer(_ => RenewActive(), null,
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)),
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)));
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

    public void CloseMap(int mapId)
    {
        foreach (var entry in _active.Where(entry => entry.Value.User.MapId == mapId).ToArray())
        {
            _active.TryRemove(entry.Key, out _);
            _tokens.Release(entry.Value.User.AccountId, entry.Value.User.AccountOwnerToken);
            _connections.Close(entry.Key);
        }
    }

    public void Begin(string sessionId, ConnectedUser user)
    {
        if (user is null) return;
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, false, Interlocked.Increment(ref _routeEpoch));
        if (!_pending.TryAdd(sessionId, command) || !_commands.TryAdd(command))
        {
            _pending.TryRemove(sessionId, out _);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, command.AdmissionId, new FieldJoinResponse(), true)));
        }
    }

    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var command) || _active.TryRemove(sessionId, out command))
            _commands.TryAdd(command with { IsLeave = true });
    }

    public bool BeginLeave(string sessionId)
    {
        if (!_active.TryRemove(sessionId, out var command)) return false;
        return _commands.TryAdd(command with { IsLeave = true });
    }

    public bool IsCurrent(string sessionId, string admissionId) => _pending.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    public void Activate(string sessionId, string admissionId)
    {
        if (_pending.TryRemove(sessionId, out var command) && command.AdmissionId == admissionId)
            _active.TryAdd(sessionId, command);
    }

    public async Task TransferAsync(FieldTransferRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.TransferId, "N", out _) || !_active.TryGetValue(request.SessionId, out var current)
            || current.AdmissionId != request.AdmissionId || current.RouteEpoch != request.RouteEpoch || current.User.MapId != request.SourceMapId
            || !_routes.TryGet(request.SourceMapId, out var source) || !_routes.TryGet(request.TargetMapId, out var target)) return;

        // prepare/commit/activate 3회 호출을 하나의 요청으로 묶는다.
        using var activity = GatewayTracing.Source.StartActivity("field transfer", ActivityKind.Server);
        var transfer = new FieldTransferCommitRequest
        {
            TransferId = request.TransferId, GatewayInstanceId = _gatewayInstanceId, SessionId = request.SessionId, AdmissionId = request.AdmissionId,
            RouteEpoch = Interlocked.Increment(ref _routeEpoch), TargetMapId = request.TargetMapId, TargetX = request.TargetX, TargetY = request.TargetY,
            AccountId = current.User.AccountId, CharacterId = current.User.CharacterId, NickName = current.User.NickName, WorldId = current.User.WorldId, ChannelId = current.User.ChannelId,
        };
        var sourceTransfer = new FieldTransferCommitRequest { TransferId = transfer.TransferId, GatewayInstanceId = transfer.GatewayInstanceId, SessionId = transfer.SessionId, AdmissionId = transfer.AdmissionId, RouteEpoch = current.RouteEpoch, TargetMapId = transfer.TargetMapId, TargetX = transfer.TargetX, TargetY = transfer.TargetY };
        if (!await PostOkAsync(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/prepare"), new FieldTransferPrepareRequest { TransferId = request.TransferId, WorldId = current.User.WorldId, TargetMapId = request.TargetMapId }, token))
        {
            await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"), sourceTransfer, token);
            return;
        }
        if (!await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/commit"), sourceTransfer, token)) return;
        var activated = await PostAsync<FieldJoinResponse>(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/activate"), transfer, token);
        if (activated is not { Result: 0 } || activated.MapId != request.TargetMapId) { _active.TryRemove(request.SessionId, out _); _connections.Close(request.SessionId); return; }
        var moved = current with { User = current.User with { MapId = request.TargetMapId }, RouteEpoch = transfer.RouteEpoch };
        if (!_active.TryUpdate(request.SessionId, moved, current)) return;
        var changed = MemoryPack.MemoryPackSerializer.Serialize(new MapChanged { MapId = activated.MapId, MapDataVersion = SharedWorld.MapCatalog.MapDataVersion, RouteEpoch = transfer.RouteEpoch, SpawnX = activated.SpawnX, SpawnY = activated.SpawnY });
        PacketHeader.Write(changed, PacketId.MapChanged);
        _connections.Send(request.SessionId, changed);
    }

    private void Run()
    {
        foreach (var command in _commands.GetConsumingEnumerable())
        {
            // Gateway는 TCP로 들어오므로 여기가 추적의 시작점이다. Field·DBWorker의 span과 로그가 이 TraceId로 이어진다.
            using var activity = GatewayTracing.Source.StartActivity("field admission", ActivityKind.Server);
            try
            {
                if (command.IsLeave)
                {
                    Leave(command);
                    _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
                    _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldLeaveResult, command.SessionId,
                        new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), false, true)));
                    continue;
                }
                var response = Join(command);
                // 이 줄이 상관 추적의 시작점이다. Field·DBWorker의 요청 로그가 같은 상관 ID로 뒤를 잇는다.
                _logger.LogInformation("Field admission requested. AccountId={AccountId} CharacterId={CharacterId} AdmissionId={AdmissionId} Result={Result}",
                    command.User.AccountId, command.User.CharacterId, command.AdmissionId, response.Result);
                _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, response, false)));
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field admission request failed. Session={SessionId}", command.SessionId);
                _dispatcher.Enqueue(NetworkPacket.Internal(command.IsLeave ? InternalPacketId.FieldLeaveResult : InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), true, command.IsLeave)));
            }
        }
    }

    private FieldJoinResponse Join(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, out var route)) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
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
        request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field join was rejected.");
        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field join response was invalid.");
    }

    private void Leave(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, out var route)) return;
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/leave"))
        {
            Content = JsonContent.Create(new FieldLeaveRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionId = command.AdmissionId }),
        };
        request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field leave was rejected.");
    }

    private void RenewActive()
    {
        // 5초 주기라 표본 비용이 문제되지 않는다. 갱신 실패를 로그에서 이어 읽으려면 상관 ID가 있어야 한다.
        using var activity = GatewayTracing.Source.StartActivity("field renew", ActivityKind.Internal);
        try
        {
            var active = _active.ToArray();
            if (active.Length == 0) return;
            foreach (var group in active.Chunk(200))
            {
                var routeGroups = group.GroupBy(item => item.Value.User.MapId);
                foreach (var routeGroup in routeGroups)
                {
                if (!_routes.TryGet(routeGroup.Key, out var route)) { Close(routeGroup); continue; }
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/renew"))
                {
                    Content = JsonContent.Create(new FieldRenewRequest
                    {
                        GatewayInstanceId = _gatewayInstanceId,
                        AdmissionIds = routeGroup.Select(item => item.Value.AdmissionId).ToList(),
                    }),
                };
                request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
                using (request)
                using (var response = _http.Send(request))
                {
                    if (!response.IsSuccessStatusCode) { Close(group); continue; }
                    var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
                    var requested = routeGroup.Select(item => item.Value.AdmissionId).ToHashSet();
                    if (result is null || result.Result != 0 || !requested.SetEquals(result.RenewedAdmissionIds.Concat(result.MissingAdmissionIds))
                        || result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any()) { Close(group); continue; }
                    foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
                    {
                        _active.TryRemove(item.Key, out _);
                        _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
                        _connections.Close(item.Key);
                    }
                    foreach (var item in routeGroup.Where(item => result.RenewedAdmissionIds.Contains(item.Value.AdmissionId)))
                    {
                        if (_tokens.Renew(item.Value.User.AccountId, item.Value.User.AccountOwnerToken)) continue;
                        _active.TryRemove(item.Key, out _);
                        _connections.Close(item.Key);
                    }
                }
                }
            }
        }
        catch (Exception exception) { _logger.LogWarning(exception, "Field lease renewal failed."); }
    }

    private async Task<bool> PostOkAsync(Uri uri, object payload, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode;
    }

    private async Task<T> PostAsync<T>(Uri uri, object payload, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) : default;
    }

    private void Close(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> commands)
    {
        foreach (var command in commands)
        {
            _active.TryRemove(command.Key, out _);
            _tokens.Release(command.Value.User.AccountId, command.Value.User.AccountOwnerToken);
            _connections.Close(command.Key);
        }
    }

    public void Dispose()
    {
        _renewTimer.Dispose();
        _commands.CompleteAdding();
        foreach (var worker in _workers) worker.Join(TimeSpan.FromSeconds(3));
        _http.Dispose();
        _commands.Dispose();
    }
}
