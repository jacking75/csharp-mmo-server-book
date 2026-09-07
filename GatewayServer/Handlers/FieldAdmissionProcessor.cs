using System.Collections.Concurrent;
using System.Collections.Generic;
using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

public sealed record FieldAdmissionCommand(string SessionId, string AdmissionId, ConnectedUser User, bool IsLeave);
public sealed record FieldAdmissionWorkResult(string SessionId, string AdmissionId, FieldJoinResponse Response, bool Unavailable);

public sealed class FieldAdmissionProcessor : IDisposable
{
    private readonly BlockingCollection<FieldAdmissionCommand> _commands;
    private readonly PacketDispatcher _dispatcher;
    private readonly ClientConnectionRegistry _connections;
    private readonly GatewayOptions _options;
    private readonly HttpClient _http;
    private readonly ILogger<FieldAdmissionProcessor> _logger;
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _pending = new();
    private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _active = new();
    private readonly Thread[] _workers;
    private readonly string _gatewayInstanceId = Guid.NewGuid().ToString("N");
    private readonly Timer _renewTimer;

    public FieldAdmissionProcessor(PacketDispatcher dispatcher, ClientConnectionRegistry connections,
        IOptions<GatewayOptions> options, ILogger<FieldAdmissionProcessor> logger)
    {
        _dispatcher = dispatcher;
        _connections = connections;
        _options = options.Value;
        _logger = logger;
        if (_options.WorldId <= 0 || !Uri.TryCreate(_options.FieldServerUrl, UriKind.Absolute, out var uri)
            || string.IsNullOrWhiteSpace(_options.FieldInternalKey))
            throw new InvalidOperationException("Gateway Field admission configuration is invalid.");

        _commands = new BlockingCollection<FieldAdmissionCommand>(Math.Max(1, _options.FieldAdmissionQueueCapacity));
        _http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.FieldAdmissionTimeoutSeconds, 1, 30)) };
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

    public void Begin(string sessionId, ConnectedUser user)
    {
        if (user is null) return;
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, false);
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

    public bool IsCurrent(string sessionId, string admissionId) => _pending.TryGetValue(sessionId, out var command)
        && command.AdmissionId == admissionId;

    public void Activate(string sessionId, string admissionId)
    {
        if (_pending.TryRemove(sessionId, out var command) && command.AdmissionId == admissionId)
            _active.TryAdd(sessionId, command);
    }

    private void Run()
    {
        foreach (var command in _commands.GetConsumingEnumerable())
        {
            try
            {
                if (command.IsLeave) { Leave(command); continue; }
                var response = Join(command);
                _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, response, false)));
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field admission request failed. Session={SessionId}", command.SessionId);
                _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), true)));
            }
        }
    }

    private FieldJoinResponse Join(FieldAdmissionCommand command)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "internal/field/join")
        {
            Content = JsonContent.Create(new FieldJoinRequest
            {
                GatewayInstanceId = _gatewayInstanceId, AdmissionId = command.AdmissionId,
                AccountId = command.User.AccountId, CharacterId = command.User.CharacterId,
                NickName = command.User.NickName, WorldId = command.User.WorldId, ChannelId = command.User.ChannelId,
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
        var request = new HttpRequestMessage(HttpMethod.Post, "internal/field/leave")
        {
            Content = JsonContent.Create(new FieldLeaveRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionId = command.AdmissionId }),
        };
        request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
        using var response = _http.Send(request);
    }

    private void RenewActive()
    {
        try
        {
            var active = _active.ToArray();
            if (active.Length == 0) return;
            foreach (var group in active.Chunk(200))
            {
                var request = new HttpRequestMessage(HttpMethod.Post, "internal/field/renew")
                {
                    Content = JsonContent.Create(new FieldRenewRequest
                    {
                        GatewayInstanceId = _gatewayInstanceId,
                        AdmissionIds = group.Select(item => item.Value.AdmissionId).ToList(),
                    }),
                };
                request.Headers.Add("X-Internal-Key", _options.FieldInternalKey);
                using (request)
                using (var response = _http.Send(request))
                {
                    if (!response.IsSuccessStatusCode) { Close(group); continue; }
                    var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
                    var requested = group.Select(item => item.Value.AdmissionId).ToHashSet();
                    if (result is null || result.Result != 0 || !requested.SetEquals(result.RenewedAdmissionIds.Concat(result.MissingAdmissionIds))
                        || result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any()) { Close(group); continue; }
                    foreach (var item in group.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
                    {
                        _active.TryRemove(item.Key, out _);
                        _connections.Close(item.Key);
                    }
                }
            }
        }
        catch (Exception exception) { _logger.LogWarning(exception, "Field lease renewal failed."); }
    }

    private void Close(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> commands)
    {
        foreach (var command in commands)
        {
            _active.TryRemove(command.Key, out _);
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
