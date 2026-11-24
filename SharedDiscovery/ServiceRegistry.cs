using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// 떠 있는 프로세스 목록을 Redis 에 두고 읽는다.
///
/// Consul·etcd 대신 Redis 를 쓰는 이유는 이미 있기 때문이다. 이 시스템의 모든 서버가 Redis 를 보고,
/// 계정 락·파티·랭킹이 이미 그 위에 있다. 등록소 하나를 위해 새 미들웨어를 세우는 것은
/// 배울 것보다 운영할 것이 더 늘어나는 선택이다.
///
/// 대신 <b>등록소만 여러 Redis 에 이중으로 쓴다</b>. 왜 그래도 되는지는
/// <see cref="ServiceRegistryConnections"/> 에 적어 두었다 — 요약하면 등록 자료가 작고, 멱등하고,
/// TTL 로 스스로 낫기 때문이다. 한 대가 죽어도 나머지로 계속 등록하고 조회한다.
///
/// 저장 구조는 둘이다.
///   - <c>service:{world}:{role}:{serviceId}</c> — 등록 내용(JSON). <b>TTL 이 있다.</b>
///   - <c>service-index:{world}:{role}</c> — 그 역할의 serviceId 집합. TTL 이 없다.
///
/// 색인을 따로 두는 이유는 조회에서 <c>SCAN</c> 을 쓰지 않기 위해서다. SCAN 은 키 공간 전체를 훑으므로
/// 게임 트래픽이 도는 Redis 에서 주기적으로 돌릴 물건이 아니다. 대신 색인에는 죽은 항목이 남을 수 있어,
/// 조회할 때 내용이 사라진 항목을 함께 지운다.
///
/// 프로세스가 죽으면 TTL 이 지나 저절로 사라진다. 정상 종료는 <see cref="Withdraw"/> 로 즉시 지운다.
/// </summary>
public sealed class ServiceRegistry(ServiceRegistryConnections connections, ILogger<ServiceRegistry> logger)
{
    /// <summary>등록이 살아 있는 시간. 심장 박동 주기의 세 배로 잡아, 한두 번 놓쳐도 사라지지 않게 한다.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private static string DetailKey(int worldId, string role, string serviceId) => $"service:{worldId}:{role}:{serviceId}";

    private static string IndexKey(int worldId, string role) => $"service-index:{worldId}:{role}";

    /// <summary>
    /// "나 여기 있다"를 알린다. 심장 박동마다 같은 호출을 되풀이해 TTL 을 민다.
    /// <b>모든 등록소 Redis 에 쓴다</b> — 한 대가 못 받아도 나머지가 받으면 증설은 계속된다.
    /// </summary>
    public void Announce(ServiceRegistration registration)
    {
        if (!registration.IsValid())
        {
            throw new InvalidOperationException("Service registration is invalid.");
        }

        var payload = JsonSerializer.Serialize(registration, SerializerOptions);
        var reached = 0;
        foreach (var connection in connections.All)
        {
            try
            {
                var database = connection.GetDatabase();
                database.StringSet(DetailKey(registration.WorldId, registration.Role, registration.ServiceId), payload, Lifetime);
                database.SetAdd(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
                reached++;
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                logger.LogWarning(exception,
                    "Service announce failed on one registry endpoint. Service={ServiceId}", registration.ServiceId);
            }
        }

        // 한 곳도 받지 못했다면 그것은 "등록소가 통째로 없다"는 뜻이라 로그의 무게가 다르다.
        if (reached == 0)
        {
            logger.LogError("Service announce reached no registry endpoint. Service={ServiceId}", registration.ServiceId);
        }
    }

    /// <summary>정상 종료. TTL 을 기다리지 않고 지워 다른 프로세스가 곧바로 알아차리게 한다.</summary>
    public void Withdraw(ServiceRegistration registration)
    {
        foreach (var connection in connections.All)
        {
            try
            {
                var database = connection.GetDatabase();
                database.KeyDelete(DetailKey(registration.WorldId, registration.Role, registration.ServiceId));
                database.SetRemove(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                logger.LogWarning(exception,
                    "Service withdraw failed on one registry endpoint. Service={ServiceId}", registration.ServiceId);
            }
        }
    }

    /// <summary>
    /// 이 월드에서 그 역할을 맡고 있는 프로세스 전부.
    ///
    /// 등록소 Redis 를 <b>모두</b> 읽어 serviceId 로 합친다. 한 대만 읽으면 그 대가 놓친 등록이
    /// 없는 것처럼 보이고, 그때 생기는 증상은 "왜인지 그 Field 로만 아무도 안 간다"라 원인을 찾기 어렵다.
    /// 어디에서도 대답을 받지 못하면 빈 목록이다 — 부르는 쪽은 그것을 "모른다"로 다뤄야 하고,
    /// 실제로 <see cref="GatewayServer"/> 의 라우트 표는 빈 결과에 표를 비우지 않는다.
    /// </summary>
    public IReadOnlyList<ServiceRegistration> Lookup(int worldId, string role)
    {
        var found = new Dictionary<string, ServiceRegistration>(StringComparer.Ordinal);
        foreach (var connection in connections.All)
        {
            try
            {
                CollectFrom(connection.GetDatabase(), worldId, role, found);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException or JsonException)
            {
                logger.LogWarning(exception,
                    "Service lookup failed on one registry endpoint. World={WorldId} Role={Role}", worldId, role);
            }
        }

        return [.. found.Values];
    }

    /// <summary>등록소 Redis 한 대에서 그 역할의 등록을 읽어 <paramref name="found"/> 에 합친다.</summary>
    private static void CollectFrom(IDatabase database, int worldId, string role, Dictionary<string, ServiceRegistration> found)
    {
        var serviceIds = database.SetMembers(IndexKey(worldId, role));
        if (serviceIds.Length == 0)
        {
            return;
        }

        var values = database.StringGet([.. serviceIds.Select(id => (RedisKey)DetailKey(worldId, role, id.ToString()))]);
        var stale = new List<RedisValue>();
        for (var index = 0; index < values.Length; index++)
        {
            if (!values[index].HasValue)
            {
                stale.Add(serviceIds[index]);
                continue;
            }

            var registration = JsonSerializer.Deserialize<ServiceRegistration>(values[index].ToString(), SerializerOptions);
            if (registration is not null && registration.IsValid())
            {
                found[registration.ServiceId] = registration;
            }
        }

        // 죽은 항목을 색인에서 걷어낸다. 그대로 두면 조회할 때마다 없는 키를 계속 묻게 된다.
        if (stale.Count > 0)
        {
            database.SetRemove(IndexKey(worldId, role), [.. stale]);
        }
    }

    /// <summary>
    /// 이 역할의 HTTP 주소 하나. 없으면 <paramref name="fallback"/> 이다.
    ///
    /// 월드마다 한 대인 서비스(DBWorker)를 부를 때 쓴다. 여러 대인 서비스에 쓰면 안 된다 —
    /// 고르는 규칙이 없으므로 어느 것이 나올지는 집합의 순서에 달렸다.
    /// </summary>
    public string ResolveHttpBaseUrl(int worldId, string role, string fallback)
        => Lookup(worldId, role).FirstOrDefault()?.HttpBaseUrl ?? fallback;
}
