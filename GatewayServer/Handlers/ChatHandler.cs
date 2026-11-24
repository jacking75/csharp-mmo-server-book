using System;
using System.Linq;
using System.Text.Json;

using MemoryPack;

using Microsoft.Extensions.Logging;

using GatewayServer.Networking;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Handlers;

/// <summary>
/// 채팅을 받아 서버 간 버스에 올린다.
///
/// 여기서 하는 일은 셋뿐이다: 검사, 금칙어 가리기, 방송. 실제 전달은
/// <see cref="ChatSubscriber"/>가 각 Gateway에서 맡는다. 보내는 쪽과 받는 쪽을 나눈 이유는
/// 같은 월드의 사람들이 여러 Gateway에 흩어져 있고, 보낸 사람의 Gateway가 그것을 모르기 때문이다.
/// </summary>
public sealed class ChatHandler(
    IConnectionMultiplexer redis,
    GatewayOptions options,
    UserManager users,
    FieldAdmissionProcessor admissions,
    ClientConnectionRegistry connections,
    ILogger<ChatHandler> logger)
{
    /// <summary>한 줄의 최대 길이. 넘으면 버린다 — 자르지 않는다. 자르면 보낸 사람이 잘린 줄 모른다.</summary>
    private const int MaxMessageLength = 200;

    private readonly MessageSigner _signer = new(options.GatewayBusKey);

    public void RegisterTo(PacketDispatcher dispatcher) => dispatcher.Map(PacketId.ChatRequest, Handle);

    private void Handle(NetworkPacket packet)
    {
        var user = users.Find(packet.SessionId);
        if (user is null)
        {
            return;
        }

        var request = MemoryPackSerializer.Deserialize<ChatRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((ChatChannel)request.Channel))
        {
            return;
        }

        var message = Sanitize(request.Message);
        if (message.Length == 0 || message.Length > MaxMessageLength)
        {
            return;
        }

        var channel = (ChatChannel)request.Channel;
        // 파티·길드 채팅은 소속을 알아야 대상을 정할 수 있다. 그 소속은 파티·길드 기능이 들여온다.
        if (channel is ChatChannel.Party or ChatChannel.Guild)
        {
            Deny(packet.SessionId, "지금은 쓸 수 없는 채팅 범위다.");
            return;
        }

        if (channel == ChatChannel.Whisper && string.IsNullOrWhiteSpace(request.Target))
        {
            Deny(packet.SessionId, "귓속말 대상이 없다.");
            return;
        }

        var broadcast = new ChatBroadcast
        {
            Channel = request.Channel,
            WorldId = options.WorldId,
            MapId = admissions.MapOf(packet.SessionId),
            SenderCharacterId = user.CharacterId,
            SenderName = user.NickName,
            TargetName = request.Target,
            Message = Mask(message),
        };

        try
        {
            redis.GetSubscriber().Publish(RedisChannel.Literal(ChatBusChannel.Name), _signer.Wrap(JsonSerializer.Serialize(broadcast)));
        }
        catch (Exception exception)
        {
            // Redis가 죽으면 채팅만 멈춘다. 전투와 이동은 이 경로를 지나지 않는다.
            logger.LogWarning(exception, "Chat publish failed. Character={CharacterId}", user.CharacterId);
            Deny(packet.SessionId, "채팅을 보낼 수 없다.");
        }
    }

    /// <summary>제어 문자를 걷어낸다. 줄바꿈 하나로 클라이언트 UI를 밀어 올리는 것을 막는다.</summary>
    private static string Sanitize(string message)
        => string.IsNullOrEmpty(message) ? string.Empty : new string([.. message.Where(character => !char.IsControl(character))]).Trim();

    /// <summary>
    /// 금칙어를 같은 길이의 *로 바꾼다. 거절하지 않고 가리는 이유는, 거절하면 보낸 사람이
    /// 어떤 단어가 걸렸는지 알아내려고 계속 시도하기 때문이다.
    /// </summary>
    private string Mask(string message)
    {
        foreach (var word in options.BannedWords)
        {
            if (string.IsNullOrWhiteSpace(word))
            {
                continue;
            }

            var index = message.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                message = message.Remove(index, word.Length).Insert(index, new string('*', word.Length));
                index = message.IndexOf(word, index + word.Length, StringComparison.OrdinalIgnoreCase);
            }
        }

        return message;
    }

    // 실패는 시스템 메시지로 되돌려 준다. 조용히 버리면 보낸 사람은 서버가 죽은 줄 안다.
    private void Deny(string sessionId, string reason)
    {
        var data = MemoryPackSerializer.Serialize(new ChatMessage
        {
            Channel = (byte)ChatChannel.All,
            SenderName = string.Empty,
            Message = reason,
        });
        PacketHeader.Write(data, PacketId.ChatMessage);
        connections.Send(sessionId, data);
    }
}
