using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// 떠 있는 프로세스 목록을 Redis 에 두고 읽는다(X02).
///
/// Consul·etcd 대신 Redis 를 쓰는 이유는 이미 있기 때문이다. 이 시스템의 모든 서버가 Redis 를 보고,
/// 계정 락·파티·랭킹이 이미 그 위에 있다. 등록소 하나를 위해 새 미들웨어를 세우는 것은
/// 배울 것보다 운영할 것이 더 늘어나는 선택이다. 대신 Redis 가 죽으면 등록소도 함께 죽는다 —
/// 그 사실은 <c>docs/production-gap.md</c> 에 남긴다.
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
public sealed class ServiceRegistry(IConnectionMultiplexer redis, ILogger<ServiceRegistry> logger)
{
    /// <summary>등록이 살아 있는 시간. 심장 박동 주기의 세 배로 잡아, 한두 번 놓쳐도 사라지지 않게 한다.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private static string DetailKey(int worldId, string role, string serviceId) => $"service:{worldId}:{role}:{serviceId}";
    private static string IndexKey(int worldId, string role) => $"service-index:{worldId}:{role}";

    /// <summary>"나 여기 있다"를 알린다. 심장 박동마다 같은 호출을 되풀이해 TTL 을 민다.</summary>
    public void Announce(ServiceRegistration registration)
    {
        if (!registration.IsValid()) throw new InvalidOperationException("Service registration is invalid.");
        try
        {
            var database = redis.GetDatabase();
            database.StringSet(DetailKey(registration.WorldId, registration.Role, registration.ServiceId),
                JsonSerializer.Serialize(registration, SerializerOptions), Lifetime);
            database.SetAdd(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Service announce failed. Service={ServiceId}", registration.ServiceId);
        }
    }

    /// <summary>정상 종료. TTL 을 기다리지 않고 지워 다른 프로세스가 곧바로 알아차리게 한다.</summary>
    public void Withdraw(ServiceRegistration registration)
    {
        try
        {
            var database = redis.GetDatabase();
            database.KeyDelete(DetailKey(registration.WorldId, registration.Role, registration.ServiceId));
            database.SetRemove(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Service withdraw failed. Service={ServiceId}", registration.ServiceId);
        }
    }

    /// <summary>이 월드에서 그 역할을 맡고 있는 프로세스 전부. Redis 가 대답하지 못하면 빈 목록이다.</summary>
    public IReadOnlyList<ServiceRegistration> Lookup(int worldId, string role)
    {
        try
        {
            var database = redis.GetDatabase();
            var serviceIds = database.SetMembers(IndexKey(worldId, role));
            if (serviceIds.Length == 0) return [];

            var values = database.StringGet([.. serviceIds.Select(id => (RedisKey)DetailKey(worldId, role, id.ToString()))]);
            var found = new List<ServiceRegistration>(values.Length);
            var stale = new List<RedisValue>();
            for (var index = 0; index < values.Length; index++)
            {
                if (!values[index].HasValue) { stale.Add(serviceIds[index]); continue; }
                var registration = JsonSerializer.Deserialize<ServiceRegistration>(values[index].ToString(), SerializerOptions);
                if (registration is not null && registration.IsValid()) found.Add(registration);
            }

            // 죽은 항목을 색인에서 걷어낸다. 그대로 두면 조회할 때마다 없는 키를 계속 묻게 된다.
            if (stale.Count > 0) database.SetRemove(IndexKey(worldId, role), [.. stale]);
            return found;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Service lookup failed. World={WorldId} Role={Role}", worldId, role);
            return [];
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
