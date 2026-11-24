using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Redis;

/// <summary>
/// 내려가는 Gateway 가 들고 있던 입장을 다른 Gateway 가 이어받을 수 있게 Redis 에 맡긴다.
///
/// 예전에는 Gateway 를 내리면 그 프로세스에 붙어 있던 세션이 전부 끊겼다. 재접속이 있었지만
/// <b>붙잡아 두는 주체가 내려가는 Gateway 자신</b>이라, 정상 종료 중에 그 손을 놓아 버렸다.
/// 그래서 사용자에게는 "튕김"이었다.
///
/// 지금은 종료 직전에 이 기록을 Redis 에 남긴다. 클라이언트가 <b>다른</b> Gateway 로 붙어 재개 토큰을
/// 내밀면, 그 Gateway 가 기록을 집어 Field 에게 "이 입장의 주인이 나로 바뀌었다"고 알린다.
/// 캐릭터는 월드에서 한 번도 나가지 않는다 — 로그인도, 저장도, 재입장도 없다.
///
/// 기록은 <b>한 번만</b> 쓰인다(GETDEL). 두 Gateway 가 같은 입장을 동시에 집으면 Field 의 주인이
/// 왔다 갔다 하므로, 집는 것 자체를 원자적으로 만든다.
/// </summary>
public sealed class HandoverStore(IConnectionMultiplexer redis, ILogger<HandoverStore> logger)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    // 키에는 재개 토큰 원문이 아니라 해시를 쓴다. 키 이름은 KEYS·MONITOR·슬로우로그에 그대로 보이므로,
    // 원문을 넣으면 Redis를 볼 수 있는 쪽이 60초 동안 남의 입장을 이어받을 수 있다.
    private static string Key(int worldId, string resumeToken)
        => $"gateway-handover:{worldId}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resumeToken))).ToLowerInvariant()}";

    /// <summary>
    /// 이어받을 수 있는 시간. Field 의 입장 lease(기본 15초)보다 짧아야 뜻이 있다 —
    /// 그보다 오래 걸리면 Field 가 먼저 캐릭터를 걷어가므로 기록이 남아 있어도 이어받을 것이 없다.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(12);

    public bool Save(int worldId, string resumeToken, HandoverRecord record)
    {
        try
        {
            return redis.GetDatabase().StringSet(Key(worldId, resumeToken), JsonSerializer.Serialize(record, SerializerOptions), Lifetime);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Handover save failed. Character={CharacterId}", record.CharacterId);
            return false;
        }
    }

    /// <summary>기록을 집어 온다. 한 번 집으면 사라진다 — 두 Gateway 가 같은 입장을 이어받지 못하게.</summary>
    public HandoverRecord Take(int worldId, string resumeToken)
    {
        try
        {
            var value = redis.GetDatabase().StringGetDelete(Key(worldId, resumeToken));
            return value.HasValue ? JsonSerializer.Deserialize<HandoverRecord>(value.ToString(), SerializerOptions) : null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Handover take failed. Token={ResumeToken}", LogMask.Fingerprint(resumeToken));
            return null;
        }
    }

    /// <summary>이어받히지 못한 기록을 지운다. 옛 Gateway 가 결국 정식 퇴장을 시켰다는 뜻이다.</summary>
    public void Discard(int worldId, string resumeToken)
    {
        try
        {
            redis.GetDatabase().KeyDelete(Key(worldId, resumeToken));
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Handover discard failed. Token={ResumeToken}", LogMask.Fingerprint(resumeToken));
        }
    }
}

/// <summary>
/// 이어받는 데 필요한 것 전부. 새 Gateway 가 이 값만으로 Field 와 계정 락을 이어받는다.
/// 비밀은 계정 lease 소유 토큰 하나뿐이고, 그것은 이미 Redis 안에 있는 값이다.
/// </summary>
public sealed record HandoverRecord
{
    public long AccountId { get; init; }
    public long CharacterId { get; init; }
    public string NickName { get; init; } = string.Empty;
    public int WorldId { get; init; }
    public int ChannelId { get; init; }
    public int MapId { get; init; }
    public string AdmissionId { get; init; } = string.Empty;
    public long RouteEpoch { get; init; }
    public string AccountOwnerToken { get; init; } = string.Empty;

    /// <summary>내려가는 Gateway 의 이름. Field 가 "지금 주인이 맞는가"를 이 값으로 확인한다.</summary>
    public string PreviousGatewayInstanceId { get; init; } = string.Empty;
}
