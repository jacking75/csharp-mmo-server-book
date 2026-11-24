using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Handlers;

/// <summary>
/// 운영 명령을 받아 실행한다.
///
/// 명령을 내리는 곳(LoginServer의 운영 API)은 어느 Gateway가 그 세션을 쥐고 있는지 모른다.
/// 그래서 Redis Pub/Sub로 방송하고, 대상을 가진 Gateway만 실제로 움직인다.
/// 전달 보장은 없다 — 그 순간 붙어 있지 않은 Gateway는 명령을 놓친다. 공지·강제 종료는 그래도 되는 일이고,
/// 놓치면 안 되는 것(계정 정지)은 DB에 남아 다음 로그인에서 다시 판정된다.
/// </summary>
public sealed class OpsSubscriber(
    IConnectionMultiplexer redis,
    GatewayOptions options,
    UserManager users,
    ClientConnectionRegistry connections,
    FieldAdmissionProcessor admissions,
    ILogger<OpsSubscriber> logger) : IHostedService
{
    private ChannelMessageQueue _queue;
    private readonly MessageSigner _signer = new(options.OpsBusKey);

    public async Task StartAsync(CancellationToken token)
    {
        _queue = await redis.GetSubscriber().SubscribeAsync(RedisChannel.Literal(OpsChannel.Name));
        _queue.OnMessage(Handle);
        logger.LogInformation("Ops subscriber started. Channel={Channel} World={WorldId}", OpsChannel.Name, options.WorldId);
    }

    public async Task StopAsync(CancellationToken token)
    {
        if (_queue is not null)
        {
            await _queue.UnsubscribeAsync();
        }
    }

    private void Handle(ChannelMessage message)
    {
        try
        {
            HandleCore(message);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Ops command handling failed.");
        }
    }

    private void HandleCore(ChannelMessage message)
    {
        OpsCommand command;
        // 서명이 없거나 틀린 명령은 Redis에 쓸 수 있는 누군가가 만든 것이다. 실행하지 않는다.
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload))
        {
            logger.LogWarning("Ops command had an invalid signature and was ignored.");
            return;
        }

        try
        {
            command = JsonSerializer.Deserialize<OpsCommand>(payload);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Ops command was not valid JSON.");
            return;
        }

        if (command is null)
        {
            return;
        }

        // WorldId 0은 전 월드다. 그 외에는 자기 월드의 명령만 실행한다.
        if (command.WorldId != 0 && command.WorldId != options.WorldId)
        {
            return;
        }

        Execute(command);
    }

    private void Execute(OpsCommand command)
    {
        switch (command.Kind)
        {
            case OpsCommandKind.Notice:
                Broadcast(command.Message);
                return;
            case OpsCommandKind.Kick:
                var kicked = admissions.Kick(command.AccountId, sessionId => Notify(sessionId, GatewayErrorCode.KickedByOperator));
                if (kicked)
                {
                    logger.LogInformation("Ops kick applied. Account={AccountId}", command.AccountId);
                }

                return;
            case OpsCommandKind.Teleport:
                var moved = admissions.Teleport(command.CharacterId, command.MapId, command.X, command.Y);
                if (moved)
                {
                    logger.LogInformation("Ops teleport applied. Character={CharacterId}", command.CharacterId);
                }

                return;
            case OpsCommandKind.Refresh:
                if (admissions.RefreshCharacter(command.CharacterId))
                {
                    logger.LogInformation("Ops refresh applied. Character={CharacterId}", command.CharacterId);
                }

                return;
            default:
                logger.LogWarning("Unknown ops command. Kind={Kind}", command.Kind);
                return;
        }
    }

    // 공지는 로그인을 마친 세션에만 보낸다. 아직 인증 전인 연결은 이 패킷을 읽을 준비가 되어 있지 않다.
    private void Broadcast(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var data = MemoryPackSerializer.Serialize(new ServerNotice { Message = text });
        PacketHeader.Write(data, PacketId.ServerNotice);

        var sent = 0;
        foreach (var (sessionId, _) in connections.Snapshot())
        {
            if (users.Find(sessionId) is null)
            {
                continue;
            }

            connections.Send(sessionId, data);
            sent++;
        }

        logger.LogInformation("Ops notice delivered. Sessions={Count}", sent);
    }

    private void Notify(string sessionId, GatewayErrorCode result)
    {
        var data = MemoryPackSerializer.Serialize(new ForceCloseNotification { Result = (short)result });
        PacketHeader.Write(data, PacketId.ForceClose);
        connections.Send(sessionId, data);
    }
}
