using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using SuperSocketLite.SocketBase;
using SuperSocketLite.SocketBase.Config;
using SuperSocketLite.SocketBase.Protocol;

using GatewayServer.Handlers;
using GatewayServer.Logging;
using GatewayServer.Redis;
using SharedProtocol;

namespace GatewayServer.Networking;

// 클라이언트 TCP 접속을 받아 EnterFieldToken을 검증하는 게이트웨이 서버.
// 호스트 수명주기(IHostedService)에 맞춰 네트워크와 패킷 처리기를 켜고 끈다.
public sealed class GatewayNetworkServer : AppServer<ClientSession, NetworkPacket>, IHostedService
{
    private readonly GatewayOptions _options;
    private readonly ILogger<GatewayNetworkServer> _logger;
    private readonly PacketDispatcher _dispatcher;
    private readonly RedisProcessor _redis;
    private readonly LoginHandler _loginHandler;
    private readonly FieldAdmissionHandler _fieldAdmissionHandler;
    private readonly FieldAdmissionProcessor _fieldAdmissionProcessor;
    private readonly MoveInputHandler _moveInputHandler;
    private readonly EquipmentHandler _equipmentHandler;
    private readonly FieldRequestHandler _fieldRequestHandler;
    private readonly LeaveFieldHandler _leaveFieldHandler;
    private readonly ChatHandler _chatHandler;
    private readonly PartyHandler _partyHandler;
    private readonly SocialHandler _socialHandler;
    private readonly ClientConnectionRegistry _connections;
    private readonly AuthTimeoutMonitor _authTimeout;
    // 클라이언트 구간 암호화(P01). 손교환은 게임 패킷 처리기가 아니라 여기서 끝난다.
    private readonly ClientLinkHandshake _clientLink;

    public GatewayNetworkServer(
        IOptions<GatewayOptions> options,
        ILogger<GatewayNetworkServer> logger,
        PacketDispatcher dispatcher,
        RedisProcessor redis,
        LoginHandler loginHandler,
        FieldAdmissionHandler fieldAdmissionHandler,
        FieldAdmissionProcessor fieldAdmissionProcessor,
        MoveInputHandler moveInputHandler,
        EquipmentHandler equipmentHandler,
        FieldRequestHandler fieldRequestHandler,
        LeaveFieldHandler leaveFieldHandler,
        ChatHandler chatHandler,
        PartyHandler partyHandler,
        SocialHandler socialHandler,
        ClientConnectionRegistry connections,
        AuthTimeoutMonitor authTimeout,
        ClientLinkHandshake clientLink)
        : base(new DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket>())
    {
        _options = options.Value;
        _logger = logger;
        _dispatcher = dispatcher;
        _redis = redis;
        _loginHandler = loginHandler;
        _fieldAdmissionHandler = fieldAdmissionHandler;
        _fieldAdmissionProcessor = fieldAdmissionProcessor;
        _moveInputHandler = moveInputHandler;
        _equipmentHandler = equipmentHandler;
        _fieldRequestHandler = fieldRequestHandler;
        _leaveFieldHandler = leaveFieldHandler;
        _chatHandler = chatHandler;
        _partyHandler = partyHandler;
        _socialHandler = socialHandler;
        _connections = connections;
        _authTimeout = authTimeout;
        _clientLink = clientLink;

        NewSessionConnected += OnConnected;
        SessionClosed += OnClosed;
        NewRequestReceived += OnPacketReceived;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Setup(new RootConfig(), BuildNetworkConfig(), logFactory: new SerilogLogFactory()))
        {
            throw new InvalidOperationException("게이트웨이 네트워크 설정 실패");
        }

        _loginHandler.RegisterTo(_dispatcher);
        _fieldAdmissionHandler.RegisterTo(_dispatcher);
        _moveInputHandler.RegisterTo(_dispatcher);
        _equipmentHandler.RegisterTo(_dispatcher);
        _fieldRequestHandler.RegisterTo(_dispatcher);
        _leaveFieldHandler.RegisterTo(_dispatcher);
        _chatHandler.RegisterTo(_dispatcher);
        _partyHandler.RegisterTo(_dispatcher);
        _socialHandler.RegisterTo(_dispatcher);
        _dispatcher.Start();
        _redis.Start();
        _authTimeout.Start();

        if (!Start())
        {
            throw new InvalidOperationException("게이트웨이 네트워크 시작 실패");
        }

        _logger.LogInformation("게이트웨이 시작. Port={Port} ClientLinkEncryption={Encrypted}", _options.Port, _clientLink.Enabled);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // 미인증 정리 타이머 -> 네트워크 -> Redis 스레드 -> 패킷 스레드 순으로 멈춰 남은 작업을 흘려보낸다.
        _authTimeout.Stop();
        Stop();
        _redis.Stop();
        _fieldAdmissionProcessor.Dispose();
        _dispatcher.Stop();
        _logger.LogInformation("게이트웨이 종료");
        return Task.CompletedTask;
    }

    private IServerConfig BuildNetworkConfig() => new ServerConfig
    {
        Name = _options.Name,
        Ip = "Any",
        Port = _options.Port,
        Mode = SocketMode.Tcp,
        MaxConnectionNumber = _options.MaxConnectionNumber,
        // 봉인된 프레임은 안쪽보다 길다(P01). 설정값은 게임 프레임의 상한을 뜻하므로 여기서 겉봉만큼 더한다 —
        // 그러지 않으면 가장 큰 시야 패킷이 봉인되는 순간 SuperSocketLite 가 그 세션을 끊는다.
        MaxRequestLength = _options.MaxRequestLength + ClientLinkCipher.Overhead,
        ReceiveBufferSize = _options.ReceiveBufferSize,
        SendBufferSize = _options.SendBufferSize,
    };

    private void OnConnected(ClientSession session)
    {
        try
        {
            _connections.Register(session);
            _logger.LogInformation("세션 {SessionId} 접속", session.SessionID);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 처리 실패", session.SessionID);
            session.Close();
        }
    }

    private void OnClosed(ClientSession session, CloseReason reason)
    {
        try
        {
            _connections.Unregister(session.SessionID);
            _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
            _logger.LogInformation("세션 {SessionId} 접속 해제: {Reason}", session.SessionID, reason);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 해제 처리 실패", session.SessionID);
        }
    }

    private void OnPacketReceived(ClientSession session, NetworkPacket packet)
    {
        try
        {
        // 손교환이 끝난 연결은 봉인된 프레임만 보낸다(P01). 봉인을 여기서 풀어 안쪽 프레임을 그대로 태운다 —
        // 그 아래(처리기·유입 제한·위조 검사)는 암호화가 있는지조차 알 필요가 없다.
        if (session.Cipher is { } cipher)
        {
            byte[] opened = [];
            if (!SecureFrame.IsSealed(packet.Data) || !cipher.TryOpen(packet.Data, out opened))
            {
                // 위조이거나 순서가 어긋났다. 어느 쪽이든 이 연결의 상태는 더 믿을 수 없다.
                _logger.LogWarning("세션 {SessionId} 봉인 해제 실패 — 종료", session.SessionID);
                session.Close();
                return;
            }
            packet = new NetworkPacket(opened) { SessionId = session.SessionID };
            _dispatcher.Enqueue(packet);
            return;
        }

        if (PacketHeader.ReadId(packet.Data) == (ushort)PacketId.SecureHandshakeRequest)
        {
            if (!_clientLink.TryComplete(session, packet.Data)) session.Close();
            return;
        }

        // 암호화를 켠 Gateway 는 손교환 전의 다른 패킷을 받지 않는다. 받아 주면 중간자가 손교환을
        // 지우는 것만으로 평문으로 되돌릴 수 있다.
        if (_clientLink.Enabled)
        {
            _logger.LogWarning("세션 {SessionId} 손교환 없이 패킷 전송 — 종료", session.SessionID);
            session.Close();
            return;
        }

        packet.SessionId = session.SessionID;
        _dispatcher.Enqueue(packet);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 패킷 처리 실패", session.SessionID);
            session.Close();
        }
    }
}
