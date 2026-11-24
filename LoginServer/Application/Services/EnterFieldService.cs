using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class EnterFieldService
{
    private readonly ICharacterInfoClient _characters;
    private readonly IRedisStore _redis;
    private readonly IMasterDataProvider _master;
    private readonly IWorldChannelProvider _channels;
    private readonly ClientAccessOptions _access;
    private readonly ServiceGate _gate;
    private readonly ILogger<EnterFieldService> _logger;

    public EnterFieldService(ICharacterInfoClient characters, IRedisStore redis, IMasterDataProvider master,
        IWorldChannelProvider channels, ClientAccessOptions access, ServiceGate gate, ILogger<EnterFieldService> logger)
    {
        _characters = characters;
        _redis = redis;
        _master = master;
        _channels = channels;
        _access = access;
        _gate = gate;
        _logger = logger;
    }

    /// <summary>마스터 자료에 있는 월드인가. 대기열은 월드별 Redis 키를 만들므로 줄을 세우기 전에 확인한다.</summary>
    public bool IsKnownWorld(Int32 worldId) => _master.TryGetWorldInfo(worldId, out _);

    /// <param name="channelId">
    /// 들어갈 채널. 0이면 서버가 고른다 — 마지막에 있던 채널이 아직 열려 있으면 그곳,
    /// 아니면 열려 있는 첫 채널이다. 채널 개념을 모르는 예전 클라이언트가 0을 보내도 그대로 동작한다.
    /// </param>
    public async Task<EnterFieldResult> EnterAsync(Int64 accountId, Int32 worldId, Int32 channelId, String nickName, UserInfo userInfo)
    {
        // 로그인만 막으면 점검 직전에 로그인해 둔 클라이언트가 그대로 들어온다.
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None)
        {
            return new EnterFieldResult { Result = gate };
        }

        if (!_master.TryGetWorldInfo(worldId, out var worldInfo))
        {
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }

        if (!HasValidGatewayAddress(worldInfo))
        {
            _logger.LogError("[EnterField] ErrorCode: {ErrorCode}", ErrorCode.InvalidWorld);
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }

        var entry = await _characters.EntryAsync(worldId, accountId, nickName);
        var errorCode = CharacterServiceErrorMapper.ToLoginError(entry.Result, entry.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        var charInfo = entry.Data;
        if (charInfo.AccountId != userInfo.AccountId)
        {
            _logger.LogError("[EnterField] ErrorCode: {ErrorCode}", ErrorCode.InvalidCharacterInfo);
            return new EnterFieldResult { Result = ErrorCode.InvalidCharacterInfo };
        }

        var channelError = SelectChannel(worldId, channelId, charInfo.ChannelNum, out var chosen);
        if (channelError != ErrorCode.None)
        {
            return new EnterFieldResult { Result = channelError };
        }

        // 정원을 넘겼으면 여기서 줄을 선다. 티켓을 발급하기 <b>전</b>이라야 한다 —
        // 발급하고 나서 막으면 Redis 에 쓰이지 않을 티켓이 남고, 그 계정은 다음 시도에서 중복 로그인으로 걸린다.
        var admission = await _redis.TryAdmitAsync(worldId, accountId, _access.WorldCapacity);
        if (!admission.Admitted)
        {
            return new EnterFieldResult { Result = ErrorCode.LoginQueued, QueuePosition = admission.Position };
        }

        userInfo.CharacterId = charInfo.CharacterId;
        userInfo.NickName = nickName;
        userInfo.WorldId = (Int16)worldId;
        userInfo.FieldChannelNum = (Int16)chosen;
        userInfo.MapId = charInfo.MapId;

        var ticket = Security.CreateAuthToken();
        errorCode = await _redis.IssueFieldTicketAsync(userInfo, ticket);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        return new EnterFieldResult
        {
            Result = ErrorCode.None,
            ChannelId = chosen,
            EnterFieldToken = ticket,
            WorldAddressIp = worldInfo.GateWayIp,
            WorldAddressPort = worldInfo.GateWayPort
        };
    }

    private static bool HasValidGatewayAddress(MasterWorldData worldInfo)
        => IPAddress.TryParse(worldInfo.GateWayIp, out _)
            && Int32.TryParse(worldInfo.GateWayPort, out var gatewayPort)
            && gatewayPort is >= 1 and <= 65535;

    // 채널은 지금 떠 있는 Field 가 정한다. 열려 있지 않은 채널을 통과시키면
    // Gateway 가 라우트를 못 찾아 입장이 조용히 실패한다 — 여기서 먼저 막는다.
    private ErrorCode SelectChannel(Int32 worldId, Int32 requestedChannel, Int32 lastChannel, out Int32 chosen)
    {
        var open = _channels.ChannelsOf(worldId);
        if (open.Count == 0)
        {
            _logger.LogError("[EnterField] no field is serving world {WorldId}", worldId);
            chosen = 0;
            return ErrorCode.InvalidWorld;
        }

        chosen = requestedChannel > 0 ? requestedChannel
            : open.Contains(lastChannel) ? lastChannel
            : open[0];

        return open.Contains(chosen) ? ErrorCode.None : ErrorCode.InvalidChannel;
    }
}
