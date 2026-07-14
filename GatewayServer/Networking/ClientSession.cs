using SuperSocketLite.SocketBase;

namespace GatewayServer.Networking;

// 클라이언트 한 명의 TCP 연결.
public class ClientSession : AppSession<ClientSession, NetworkPacket>
{
}
