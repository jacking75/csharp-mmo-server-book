using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// 등록소가 쓰는 Redis <b>여러 대</b>.
///
/// 예전에는 등록소가 게임 Redis 한 대에 그대로 걸려 있었다. 그 한 대가 죽으면 이미 붙어 있는 링크는
/// 그대로 돌지만 <b>그동안 증설을 할 수 없다</b> — 새 Gateway 가 라우트를 배우지 못하기 때문이다.
///
/// 여기서 줄이는 의존은 둘이다.
///   * <b>분리</b> — 등록소 주소를 따로 설정할 수 있다(<c>Discovery:Redis</c>). 비우면 예전처럼 게임 Redis 를 쓴다.
///   * <b>이중화</b> — 주소를 쉼표로 여러 개 적으면 <b>전부에 쓰고 아무 데서나 읽는다.</b>
///
/// 합의(consensus) 없이 여러 곳에 같이 써도 되는 이유는 자료의 성질에 있다 — 등록 내용은 작고,
/// 같은 값을 몇 번 써도 결과가 같고(멱등), TTL 로 스스로 낫는다. 한쪽이 잠깐 못 받아도 다음 심장 박동이
/// 메우고, 죽은 항목은 시간이 지나면 사라진다. 그래서 Sentinel·Cluster 를 세우지 않고도
/// "한 대가 죽어도 증설은 계속된다"를 얻는다.
///
/// 대신 이것으로 <b>대체되지 않는 것</b>도 분명하다 — 계정 락·파티·랭킹·대기열은 여전히 게임 Redis 한 대의
/// 것이고, 그 자료는 멱등하지도 작지도 않아 같은 방법을 쓸 수 없다. 그쪽은 Sentinel 이 답이다.
/// </summary>
public sealed class ServiceRegistryConnections : IDisposable
{
    private readonly IConnectionMultiplexer[] _connections;
    private readonly bool _ownsConnections;

    private ServiceRegistryConnections(IConnectionMultiplexer[] connections, bool ownsConnections)
    {
        _connections = connections;
        _ownsConnections = ownsConnections;
    }

    /// <summary>등록소가 쓸 Redis 주소. 비어 있으면 게임 Redis 를 그대로 쓴다.</summary>
    public const string ConfigurationKey = "Discovery:Redis";

    public IReadOnlyList<IConnectionMultiplexer> All => _connections;

    /// <summary>등록소를 따로 세우지 않은 환경. 게임 Redis 하나를 그대로 본다(예전과 같다).</summary>
    public static ServiceRegistryConnections Shared(IConnectionMultiplexer redis) => new([redis], ownsConnections: false);

    /// <summary>
    /// 쉼표로 나눈 주소마다 연결을 하나씩 연다. 주소가 비어 있으면 <paramref name="fallback"/> 하나를 쓴다.
    /// 지금 닿지 않는 주소도 연결 객체는 만든다 — 나중에 살아나면 저절로 다시 붙는다.
    /// </summary>
    public static ServiceRegistryConnections Create(string? endpoints, IConnectionMultiplexer fallback, ILogger logger)
    {
        var addresses = (endpoints ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (addresses.Length == 0)
        {
            return Shared(fallback);
        }

        var connections = new List<IConnectionMultiplexer>(addresses.Length);
        foreach (var address in addresses)
        {
            var options = ConfigurationOptions.Parse(address);
            // 한 대가 죽어 있어도 기동은 계속돼야 한다. 그것을 견디는 것이 이중화의 전부다.
            options.AbortOnConnectFail = false;
            connections.Add(ConnectionMultiplexer.Connect(options));
        }

        logger.LogInformation("Service registry is using {Count} Redis endpoint(s): {Endpoints}",
            connections.Count, string.Join(", ", addresses));

        return new ServiceRegistryConnections([.. connections], ownsConnections: true);
    }

    public void Dispose()
    {
        if (!_ownsConnections)
        {
            return;
        }

        foreach (var connection in _connections)
        {
            connection.Dispose();
        }
    }
}
