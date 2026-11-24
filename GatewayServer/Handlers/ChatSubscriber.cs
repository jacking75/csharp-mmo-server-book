using System;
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
/// 버스에 올라온 채팅을 자기 세션 중 대상자에게 내보낸다.
///
/// 범위 판정을 받는 쪽에서 하는 것이 요점이다. 보내는 Gateway는 "누가 어디에 붙어 있는가"를 모르고,
/// 각 Gateway는 자기 세션에 대해서만 그것을 안다. 그래서 방송은 그대로 흘리고 걸러 내기만 각자 한다.
/// </summary>
public sealed class ChatSubscriber(
    IConnectionMultiplexer redis,
    GatewayOptions options,
    UserManager users,
    FieldAdmissionProcessor admissions,
    ClientConnectionRegistry connections,
    ILogger<ChatSubscriber> logger) : IHostedService
{
    private ChannelMessageQueue _queue;
    private readonly MessageSigner _signer = new(options.GatewayBusKey);

    public async Task StartAsync(CancellationToken token)
    {
        _queue = await redis.GetSubscriber().SubscribeAsync(RedisChannel.Literal(ChatBusChannel.Name));
        _queue.OnMessage(Handle);
        logger.LogInformation("Chat subscriber started. Channel={Channel} World={WorldId}", ChatBusChannel.Name, options.WorldId);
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
            logger.LogError(exception, "Chat broadcast handling failed.");
        }
    }

    private void HandleCore(ChannelMessage message)
    {
        ChatBroadcast broadcast;
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload))
        {
            logger.LogWarning("Chat broadcast had an invalid signature and was ignored.");
            return;
        }

        try
        {
            broadcast = JsonSerializer.Deserialize<ChatBroadcast>(payload);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Chat broadcast was not valid JSON.");
            return;
        }

        if (broadcast is null || broadcast.WorldId != options.WorldId)
        {
            return;
        }

        var data = MemoryPackSerializer.Serialize(new ChatMessage
        {
            Channel = broadcast.Channel,
            SenderName = broadcast.SenderName,
            Message = broadcast.Message,
        });
        PacketHeader.Write(data, PacketId.ChatMessage);

        foreach (var (sessionId, _) in connections.Snapshot())
        {
            var user = users.Find(sessionId);
            if (user is null || !Receives(broadcast, sessionId, user))
            {
                continue;
            }

            connections.Send(sessionId, data);
        }
    }

    private bool Receives(ChatBroadcast broadcast, string sessionId, ConnectedUser user) => (ChatChannel)broadcast.Channel switch
    {
        ChatChannel.All => true,
        // 맵은 지금 서 있는 맵으로 본다. 입장 때 정한 맵을 쓰면 포탈로 옮긴 사람이 옛 맵의 대화를 계속 듣는다.
        ChatChannel.Map => admissions.MapOf(sessionId) == broadcast.MapId,
        // 귓속말은 받는 사람과 보낸 사람 둘 다에게 간다. 보낸 쪽에도 보여야 대화가 이어진다.
        ChatChannel.Whisper => string.Equals(user.NickName, broadcast.TargetName, StringComparison.Ordinal)
            || user.CharacterId == broadcast.SenderCharacterId,
        _ => false,
    };
}
