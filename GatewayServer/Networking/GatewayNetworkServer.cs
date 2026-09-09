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
        AuthTimeoutMonitor authTimeout)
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

        _logger.LogInformation("게이트웨이 시작. Port={Port}", _options.Port);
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
        MaxRequestLength = _options.MaxRequestLength,
        ReceiveBufferSize = _options.ReceiveBufferSize,
        SendBufferSize = _options.SendBufferSize,
    };

    private void OnConnected(ClientSession session)
    {
        _connections.Register(session);
        _logger.LogInformation("세션 {SessionId} 접속", session.SessionID);
    }

    private void OnClosed(ClientSession session, CloseReason reason)
    {
        _connections.Unregister(session.SessionID);
        _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
        _logger.LogInformation("세션 {SessionId} 접속 해제: {Reason}", session.SessionID, reason);
    }

    private void OnPacketReceived(ClientSession session, NetworkPacket packet)
    {
        packet.SessionId = session.SessionID;
        _dispatcher.Enqueue(packet);
    }
}
