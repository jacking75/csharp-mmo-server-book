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
public sealed partial class GatewayNetworkServer : AppServer<ClientSession, NetworkPacket>, IHostedService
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
    // 클라이언트 구간 암호화. 손교환은 게임 패킷 처리기가 아니라 여기서 끝난다.
    private readonly ClientLinkHandshake _clientLink;
    private readonly ClientAddressGuard _addressGuard;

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
        ClientLinkHandshake clientLink,
        ClientAddressGuard addressGuard)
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
        _addressGuard = addressGuard;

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

        RegisterHandlers();
        _dispatcher.Start();
        _redis.Start();
        _authTimeout.Start();

        if (!Start())
        {
            throw new InvalidOperationException("게이트웨이 네트워크 시작 실패");
        }

        _logger.LogInformation("Gateway started. Port={Port} ClientLinkEncryption={Encrypted}", _options.Port, _clientLink.Enabled);
        return Task.CompletedTask;
    }

    private void RegisterHandlers()
    {
        _loginHandler.RegisterTo(_dispatcher);
        _fieldAdmissionHandler.RegisterTo(_dispatcher);
        _moveInputHandler.RegisterTo(_dispatcher);
        _equipmentHandler.RegisterTo(_dispatcher);
        _fieldRequestHandler.RegisterTo(_dispatcher);
        _leaveFieldHandler.RegisterTo(_dispatcher);
        _chatHandler.RegisterTo(_dispatcher);
        _partyHandler.RegisterTo(_dispatcher);
        _socialHandler.RegisterTo(_dispatcher);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // 미인증 정리 타이머 -> 네트워크 -> Redis 스레드 -> 패킷 스레드 순으로 멈춰 남은 작업을 흘려보낸다.
        _authTimeout.Stop();
        Stop();
        _redis.Stop();
        _fieldAdmissionProcessor.Dispose();
        _dispatcher.Stop();
        _logger.LogInformation("Gateway stopped");
        return Task.CompletedTask;
    }

    private IServerConfig BuildNetworkConfig() => new ServerConfig
    {
        Name = _options.Name,
        Ip = "Any",
        Port = _options.Port,
        Mode = SocketMode.Tcp,
        MaxConnectionNumber = _options.MaxConnectionNumber,
        // 봉인된 프레임은 안쪽보다 길다. 설정값은 게임 프레임의 상한을 뜻하므로 여기서 겉봉만큼 더한다 —
        // 그러지 않으면 가장 큰 시야 패킷이 봉인되는 순간 SuperSocketLite 가 그 세션을 끊는다.
        MaxRequestLength = _options.MaxRequestLength + ClientLinkCipher.Overhead,
        ReceiveBufferSize = _options.ReceiveBufferSize,
        SendBufferSize = _options.SendBufferSize,
        // 접속 이벤트를 풀에 던지지 않고 수락 경로에서 끝낸다. 기본값이면 해제 이벤트가 접속 이벤트보다 먼저 돌 수 있어
        // 닫힌 세션이 레지스트리에 남고(유령 세션) 주소별 연결 수도 돌아오지 않는다. OnConnected 는 등록뿐이라 짧다.
        SyncSessionConnectedEvent = true,
    };
}
