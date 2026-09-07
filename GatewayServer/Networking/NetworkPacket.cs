using SuperSocketLite.SocketBase.Protocol;

using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Networking;

// 수신했거나 서버 내부에서 만든 한 개의 프레이밍된 패킷. 패킷 처리 큐를 흐른다.
public sealed class NetworkPacket : BinaryRequestInfo
{
    // 이 패킷을 보낸(또는 향하는) 클라이언트 세션 ID.
    public string SessionId;

    // 헤더 + 바디 전체 바이트. 내부 패킷은 6바이트 헤더만 담는다.
    public byte[] Data;

    // 내부 패킷이 스레드 사이로 전달하는 부가 데이터. 네트워크 패킷은 null.
    public object Payload;

    // 서버 내부에서 만든 패킷이면 true. 네트워크에서 수신한 패킷은 false.
    // 내부 전용 PacketId(위조 검사)와 큐 소프트 리밋(면제)에서 이 값을 본다.
    public bool IsInternal { get; private init; }

    public NetworkPacket(byte[] data)
        : base(null, data)
    {
        Data = data;
    }

    // 접속 해제를 처리 스레드에 순서대로 태우기 위한 내부 통지 패킷.
    public static NetworkPacket ClientDisconnected(string sessionId)
    {
        var data = new byte[PacketHeader.Size];
        PacketHeader.WriteId(data, (ushort)InternalPacketId.ClientDisconnected);
        return new NetworkPacket(data) { SessionId = sessionId, IsInternal = true };
    }

    // Redis 처리 스레드가 패킷 처리 스레드로 결과를 되돌려 줄 때 쓰는 내부 패킷.
    // SessionId는 샤드 라우팅 키이므로 반드시 채운다.
    public static NetworkPacket Internal(InternalPacketId id, string sessionId, object payload)
    {
        var data = new byte[PacketHeader.Size];
        PacketHeader.WriteId(data, (ushort)id);
        return new NetworkPacket(data) { SessionId = sessionId, Payload = payload, IsInternal = true };
    }
}
