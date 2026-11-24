using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using LoginServer.Infrastructure.Ops;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SharedProtocol;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

/// <summary>
/// 점검 상태와 운영 명령을 Redis로 다룬다.
///
/// 점검 상태의 원본은 Account DB(<see cref="MaintenanceStateRepository"/>)이고, Redis 키 하나(<c>ops:maintenance</c>)는
/// 로그인이 읽는 빠른 사본이다. 사본에 TTL을 두지 않는 것이 중요하다 — 점검이 시간이 지나 저절로 풀리면
/// 아무도 켠 적 없는 상태로 서비스가 열린다. TTL이 없어도 Redis가 영속화 없이 재시작하면 키는 사라지지만,
/// 읽을 때 키가 없으면 원본에서 되살리므로 점검이 풀리지 않는다.
/// </summary>
public sealed class OpsRedisStore : IOpsStore
{
    private const string MaintenanceKey = "ops:maintenance";

    /// <summary>
    /// 점검 상태를 이만큼 기억한다. 로그인 한 번에 이 값을 두 번 보므로(계정을 알기 전·후) 매번 Redis에
    /// 물으면 로그인마다 왕복이 두 번 늘어난다. 점검을 켠 뒤 최대 이만큼 늦게 반영되는 것은 감수한다 —
    /// 점검은 초 단위로 정확할 필요가 없고, 로그인 지연은 사용자가 바로 느낀다.
    /// </summary>
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(1);

    private readonly IConnectionMultiplexer _connection;
    private readonly MaintenanceStateRepository _durableState;
    private readonly ILogger<OpsRedisStore> _logger;
    private readonly object _cacheGate = new();
    private MaintenanceState _cached = new();
    private long _cachedAtTimestamp;

    // 운영 명령에 서명을 붙여 방송한다. Gateway는 서명이 맞는 명령만 실행한다.
    private readonly MessageSigner _busSigner;

    public OpsRedisStore(IConnectionMultiplexer connection, MaintenanceStateRepository durableState,
        ILogger<OpsRedisStore> logger, IConfiguration configuration)
    {
        _connection = connection;
        _durableState = durableState;
        _logger = logger;
        _busSigner = new MessageSigner(configuration["Security:OpsBusKey"] ?? string.Empty);
    }

    public async Task<MaintenanceState> GetMaintenanceAsync()
    {
        lock (_cacheGate)
        {
            if (_cachedAtTimestamp != 0 && Stopwatch.GetElapsedTime(_cachedAtTimestamp) < CacheLifetime)
            {
                return _cached;
            }
        }

        MaintenanceState state;
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(MaintenanceKey);
            state = value.HasValue
                ? JsonSerializer.Deserialize<MaintenanceState>(value.ToString()) ?? new MaintenanceState()
                : await RestoreFromDurableAsync();
        }
        catch (Exception e)
        {
            // Redis를 못 읽는다. 원본(DB)이 있으니 거기서 읽는다.
            _logger.LogError(e, "Maintenance state lookup in Redis failed. Falling back to the database.");
            try
            {
                state = await _durableState.ReadAsync() ?? new MaintenanceState();
            }
            catch (Exception databaseError)
            {
                // 둘 다 모른다. 여기서 "점검 중"으로 답하면 장애가 서비스 정지로 번지므로 "점검 아님"으로 둔다.
                _logger.LogError(databaseError, "Maintenance state lookup failed in both Redis and the database.");
                return new MaintenanceState();
            }
        }

        Remember(state);
        return state;
    }

    // Redis에 키가 없다 — 켠 적이 없거나, Redis가 재시작되어 사본을 잃었다. 원본에서 읽어 사본을 되살린다.
    private async Task<MaintenanceState> RestoreFromDurableAsync()
    {
        var durable = await _durableState.ReadAsync();
        if (durable is null)
        {
            return new MaintenanceState();
        }

        // NX: 그 사이 다른 인스턴스가 새 상태를 쓴 경우 덮어쓰지 않는다.
        await _connection.GetDatabase().StringSetAsync(MaintenanceKey, JsonSerializer.Serialize(durable), when: When.NotExists);
        _logger.LogWarning("Maintenance state was restored from the database because Redis had no copy. Enabled={Enabled}",
            durable.Enabled);
        return durable;
    }

    public async Task SetMaintenanceAsync(MaintenanceState state)
    {
        // 원본을 먼저 쓴다. 사본(Redis)만 쓰고 원본 쓰기가 실패하면 Redis 재시작 때 점검이 풀린다.
        await _durableState.SaveAsync(state);
        await _connection.GetDatabase().StringSetAsync(MaintenanceKey, JsonSerializer.Serialize(state));

        // 명령을 받은 인스턴스는 즉시 반영한다. 다른 인스턴스는 캐시 수명만큼 늦게 본다.
        Remember(state);
    }

    private void Remember(MaintenanceState state)
    {
        lock (_cacheGate)
        {
            _cached = state;
            _cachedAtTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public async Task<long> PublishAsync(OpsCommand command)
    {
        try
        {
            return await _connection.GetSubscriber().PublishAsync(
                RedisChannel.Literal(OpsChannel.Name), _busSigner.Wrap(JsonSerializer.Serialize(command)));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Ops command publish failed. Kind={Kind}", command.Kind);
            return 0;
        }
    }
}
