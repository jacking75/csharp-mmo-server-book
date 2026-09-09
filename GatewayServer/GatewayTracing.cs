using System.Diagnostics;

namespace GatewayServer;

// Gateway는 클라이언트를 TCP로 받으므로 ASP.NET Core 계측이 만들어 주는 시작점이 없다. 추적은 여기서 시작한다.
// 여기서 만든 span의 TraceId가 traceparent로 Field·DBWorker까지 이어지고, 그대로 네 서버 로그의 CorrelationId가 된다.
public static class GatewayTracing
{
    public const string ActivitySourceName = "MMORPG.Gateway";

    public static readonly ActivitySource Source = new(ActivitySourceName);
}
