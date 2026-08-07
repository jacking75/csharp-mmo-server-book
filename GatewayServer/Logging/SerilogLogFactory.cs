using SuperSocketLite.SocketBase.Logging;

namespace GatewayServer.Logging;

// SuperSocketLite가 내부 로거를 만들 때 사용하는 팩토리. Serilog로 연결한다.
public sealed class SerilogLogFactory : ILogFactory
{
    public ILog GetLog(string name) => new SerilogLogAdapter(name);
}
