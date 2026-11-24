using System;

using Microsoft.Extensions.Logging;

using SuperSocketLite.SocketBase;

using SharedProtocol;

namespace GatewayServer.Networking;

// 세션 이벤트(IO 스레드): 접속·해제와 수신 프레임의 봉인 해제·손교환.
public sealed partial class GatewayNetworkServer
{
    private static string AddressOf(ClientSession session)
        => session.RemoteEndPoint?.Address.ToString() ?? "unknown";

    private void OnConnected(ClientSession session)
    {
        try
        {
            // 로그인 전이라 이 연결이 누구인지 모른다. 주소 단위 상한을 넘으면 등록하기 전에 끊는다.
            var address = AddressOf(session);
            if (!_addressGuard.TryAcquire(address))
            {
                _logger.LogWarning("Session {SessionId} closed: concurrent connection limit exceeded for address {Address}",
                    session.SessionID, address);
                session.Close();
                return;
            }

            session.CountedAddress = address;
            _connections.Register(session);
            _logger.LogInformation("Session {SessionId} connected", session.SessionID);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Session {SessionId} connect handling failed", session.SessionID);
            session.Close();
        }
    }

    private void OnClosed(ClientSession session, CloseReason reason)
    {
        try
        {
            // 상한 초과로 거절된 연결은 센 적이 없으므로 돌려주지 않는다.
            if (session.CountedAddress is { } address)
            {
                _addressGuard.Release(address);
            }

            _connections.Unregister(session.SessionID);
            _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
            _logger.LogInformation("Session {SessionId} disconnected: {Reason}", session.SessionID, reason);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Session {SessionId} disconnect handling failed", session.SessionID);
        }
    }

    private void OnPacketReceived(ClientSession session, NetworkPacket packet)
    {
        try
        {
            // 손교환이 끝난 연결은 봉인된 프레임만 보낸다. 봉인을 여기서 풀어 안쪽 프레임을 그대로 태운다 —
            // 그 아래(처리기·유입 제한·위조 검사)는 암호화가 있는지조차 알 필요가 없다.
            if (session.Cipher is { } cipher)
            {
                EnqueueSealed(session, cipher, packet);
                return;
            }

            if (PacketHeader.ReadId(packet.Data) == (ushort)PacketId.SecureHandshakeRequest)
            {
                HandleHandshake(session, packet);
                return;
            }

            // 암호화를 켠 Gateway 는 손교환 전의 다른 패킷을 받지 않는다. 받아 주면 중간자가 손교환을
            // 지우는 것만으로 평문으로 되돌릴 수 있다.
            if (_clientLink.Enabled)
            {
                _logger.LogWarning("Session {SessionId} closed: packet sent without handshake", session.SessionID);
                session.Close();
                return;
            }

            packet.SessionId = session.SessionID;
            _dispatcher.Enqueue(packet);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Session {SessionId} packet handling failed", session.SessionID);
            session.Close();
        }
    }

    private void EnqueueSealed(ClientSession session, ClientLinkCipher cipher, NetworkPacket packet)
    {
        byte[] opened = [];
        if (!SecureFrame.IsSealed(packet.Data) || !cipher.TryOpen(packet.Data, out opened))
        {
            // 위조이거나 순서가 어긋났다. 어느 쪽이든 이 연결의 상태는 더 믿을 수 없다.
            _logger.LogWarning("Session {SessionId} closed: unseal failed", session.SessionID);
            session.Close();
            return;
        }

        _dispatcher.Enqueue(new NetworkPacket(opened) { SessionId = session.SessionID });
    }

    private void HandleHandshake(ClientSession session, NetworkPacket packet)
    {
        if (!_addressGuard.AllowHandshake(session.CountedAddress ?? AddressOf(session)))
        {
            _logger.LogWarning("Session {SessionId} closed: handshake attempt limit exceeded", session.SessionID);
            session.Close();
            return;
        }

        if (!_clientLink.TryComplete(session, packet.Data))
        {
            session.Close();
        }
    }
}
