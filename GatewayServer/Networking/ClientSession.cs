using System.Threading;

using SuperSocketLite.SocketBase;

using SharedProtocol;

namespace GatewayServer.Networking;

// 클라이언트 한 명의 TCP 연결.
public class ClientSession : AppSession<ClientSession, NetworkPacket>
{
    private ClientLinkCipher _cipher;
    private readonly object _sendGate = new();
    private bool _closed;

    /// <summary>
    /// 이 연결의 봉인 상태(P01). 손교환이 끝나기 전에는 null 이고, 그 뒤로는 모든 프레임이 이것을 지난다.
    ///
    /// 쓰는 쪽은 수신 IO 스레드 하나뿐이고, 읽는 쪽은 여러 패킷 스레드다. 그래서 읽고 쓰는 것을
    /// <see cref="Volatile"/> 로 감싼다 — 손교환 직후의 첫 응답이 다른 스레드에 안 보이면
    /// 그 한 통만 평문으로 나가고 클라이언트는 그것을 읽지 못한다.
    /// </summary>
    public ClientLinkCipher Cipher
    {
        get => Volatile.Read(ref _cipher);
        set => Volatile.Write(ref _cipher, value);
    }

    // 암호문 순번과 실제 송신 큐 순서는 같아야 한다. Seal 안의 잠금만으로는 두 호출 사이의 추월을 막지 못한다.
    internal void SendFrame(byte[] data)
    {
        lock (_sendGate)
        {
            if (_closed) return;
            QueueFrame(Cipher is { } cipher ? cipher.Seal(data) : data);
        }
    }

    protected virtual void QueueFrame(byte[] data) => Send(data, 0, data.Length);

    protected override void OnSessionClosed(CloseReason reason)
    {
        lock (_sendGate)
        {
            _closed = true;
            Cipher?.Dispose();
            Cipher = null;
        }
        base.OnSessionClosed(reason);
    }
}
