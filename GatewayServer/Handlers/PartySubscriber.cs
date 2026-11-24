using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using GatewayServer.Networking;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Handlers;

/// <summary>
/// 버스에 올라온 파티 소식을 자기 세션 중 대상자에게 내보낸다.
/// 채팅·운영 명령과 같은 구조다 — 상태는 공유하고, 전달은 세션을 쥔 쪽이 한다.
/// </summary>
public sealed class PartySubscriber(
    IConnectionMultiplexer redis,
    GatewayOptions options,
    UserManager users,
    ClientConnectionRegistry connections,
    ILogger<PartySubscriber> logger) : IHostedService
{
    private ChannelMessageQueue _queue;
    private readonly MessageSigner _signer = new(options.GatewayBusKey);

    public async Task StartAsync(CancellationToken token)
    {
        _queue = await redis.GetSubscriber().SubscribeAsync(RedisChannel.Literal(PartyBusChannel.Name));
        _queue.OnMessage(Handle);
        logger.LogInformation("Party subscriber started. Channel={Channel} World={WorldId}", PartyBusChannel.Name, options.WorldId);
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
            logger.LogError(exception, "Party broadcast handling failed.");
        }
    }

    private void HandleCore(ChannelMessage message)
    {
        PartyBroadcast broadcast;
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload))
        {
            logger.LogWarning("Party broadcast had an invalid signature and was ignored.");
            return;
        }

        try
        {
            broadcast = JsonSerializer.Deserialize<PartyBroadcast>(payload);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Party broadcast was not valid JSON.");
            return;
        }

        if (broadcast is null || broadcast.WorldId != options.WorldId)
        {
            return;
        }

        if (broadcast.Kind == "invite")
        {
            DeliverInvite(broadcast);
            return;
        }

        DeliverState(broadcast);
    }

    private void DeliverInvite(PartyBroadcast broadcast)
    {
        var sessionId = users.FindSessionByCharacter(broadcast.TargetCharacterId);
        if (sessionId is null)
        {
            return;
        }

        var invite = MemoryPackSerializer.Serialize(new PartyInviteNotice { InviterName = broadcast.InviterName });
        PacketHeader.Write(invite, PacketId.PartyInviteNotice);
        connections.Send(sessionId, invite);
    }

    private void DeliverState(PartyBroadcast broadcast)
    {
        // 해산은 그 순간의 명단 전원에게, 목록 변경은 새 명단 전원에게 간다.
        // 추방당한 한 명에게만 보내는 빈 목록은 TargetCharacterId 로 구분한다.
        var members = broadcast.State?.Members ?? [];
        var notice = MemoryPackSerializer.Serialize(new PartyStateNotice
        {
            Result = (short)PartyResult.None,
            LeaderCharacterId = broadcast.Kind == "disband" ? 0 : broadcast.State?.LeaderCharacterId ?? 0,
            Members = broadcast.Kind == "disband"
                ? []
                : [.. members.Select(member => new PartyMemberEntry { CharacterId = member.CharacterId, Name = member.Name })],
        });
        PacketHeader.Write(notice, PacketId.PartyStateNotice);

        var receivers = broadcast.TargetCharacterId != 0
            ? [broadcast.TargetCharacterId]
            : members.Select(member => member.CharacterId).ToArray();
        foreach (var characterId in receivers)
        {
            var sessionId = users.FindSessionByCharacter(characterId);
            if (sessionId is not null)
            {
                connections.Send(sessionId, notice);
            }
        }
    }
}
