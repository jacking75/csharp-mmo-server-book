using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Application.Services;

/// <summary>
/// 라이브 운영 도구의 유스케이스(O05). 점검·공지·GM 명령·제재가 전부 여기를 지난다.
///
/// 모든 행위가 <see cref="IOpsAuditLog"/>에 한 줄을 남긴다. 실패한 시도도 남긴다 —
/// "왜 안 됐냐"는 문의에 답하려면 성공만큼 실패가 중요하다.
/// </summary>
public class OpsService
{
    private readonly IOpsStore _ops;
    private readonly IAccountSanctionRepository _sanctions;
    private readonly IOpsAuditLog _audit;
    private readonly IGmClient _gm;
    private readonly ILogger<OpsService> _logger;

    public OpsService(IOpsStore ops, IAccountSanctionRepository sanctions, IOpsAuditLog audit, IGmClient gm,
        ILogger<OpsService> logger)
    {
        _ops = ops;
        _sanctions = sanctions;
        _audit = audit;
        _gm = gm;
        _logger = logger;
    }

    public Task<MaintenanceState> GetMaintenanceAsync() => _ops.GetMaintenanceAsync();

    public async Task<OpsResult> SetMaintenanceAsync(String actor, MaintenanceState state, String reason)
    {
        await _ops.SetMaintenanceAsync(state);
        // 점검을 켜면 그 사실을 접속자에게도 알린다. 알리지 않고 끊으면 장애와 구분되지 않는다.
        if (state.Enabled) await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, Message = MaintenanceNotice(state) });
        return await AuditAsync(actor, "maintenance", reason, $"enabled={state.Enabled} allowed={state.AllowedAccountIds.Count}", OpsResult.Ok);
    }

    public async Task<OpsResult> NoticeAsync(String actor, Int32 worldId, String message)
    {
        if (String.IsNullOrWhiteSpace(message) || message.Length > 200) return OpsResult.InvalidRequest;
        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, WorldId = worldId, Message = message });
        return await AuditAsync(actor, "notice", String.Empty, $"world={worldId} receivers={receivers} message={message}", OpsResult.Ok);
    }

    public async Task<OpsResult> KickAsync(String actor, Int64 accountId, String reason)
    {
        if (accountId <= 0) return OpsResult.InvalidRequest;
        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Kick, AccountId = accountId });
        return await AuditAsync(actor, "kick", reason, $"receivers={receivers}", OpsResult.Ok, accountId);
    }

    public async Task<OpsResult> TeleportAsync(String actor, Int32 worldId, Int64 characterId, Int32 mapId, Single x, Single y, String reason)
    {
        if (worldId <= 0 || characterId <= 0 || mapId <= 0) return OpsResult.InvalidRequest;
        var receivers = await _ops.PublishAsync(new OpsCommand
        {
            Kind = OpsCommandKind.Teleport, WorldId = worldId, CharacterId = characterId, MapId = mapId, X = x, Y = y
        });
        return await AuditAsync(actor, "teleport", reason, $"world={worldId} map={mapId} x={x} y={y} receivers={receivers}",
            OpsResult.Ok, 0, characterId);
    }

    /// <summary>계정을 정지한다. <paramref name="minutes"/>가 0이면 무기한이다.</summary>
    public async Task<OpsResult> BanAsync(String actor, Int64 accountId, Int32 minutes, String reason)
    {
        if (accountId <= 0 || minutes < 0) return OpsResult.InvalidRequest;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _sanctions.UpsertAsync(new AccountSanction
        {
            AccountId = accountId,
            Kind = AccountSanction.Ban,
            Reason = reason,
            IssuedBy = actor,
            IssuedAtUnixMs = now,
            EndsAtUnixMs = minutes == 0 ? 0 : now + minutes * 60_000L,
        });
        // 정지는 다음 로그인만 막는다. 이미 접속 중이면 끊어야 제재가 지금부터 효력을 갖는다.
        await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Kick, AccountId = accountId });
        return await AuditAsync(actor, "ban", reason, $"minutes={minutes}", OpsResult.Ok, accountId);
    }

    public async Task<OpsResult> UnbanAsync(String actor, Int64 accountId, String reason)
    {
        if (accountId <= 0) return OpsResult.InvalidRequest;
        await _sanctions.RemoveAsync(accountId);
        return await AuditAsync(actor, "unban", reason, String.Empty, OpsResult.Ok, accountId);
    }

    public Task<AccountSanction> FindSanctionAsync(Int64 accountId) => _sanctions.FindAsync(accountId);

    public async Task<(OpsResult Result, GmCharacterData Character)> CharacterAsync(String actor, Int32 worldId, Int64 characterId)
    {
        var response = await _gm.CharacterAsync(worldId, characterId);
        var result = Map(response.Result);
        await AuditAsync(actor, "character-lookup", String.Empty, $"world={worldId}", result, 0, characterId);
        return (result, response.Data);
    }

    public async Task<OpsResult> GrantItemAsync(String actor, GmItemGrantRequest request, String reason)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || request.ItemCode <= 0 || request.Quantity is < 1 or > 100
            || !Guid.TryParseExact(request.RequestId, "N", out _))
            return OpsResult.InvalidRequest;
        var response = await _gm.GrantItemAsync(request);
        var result = Map(response.Result);
        // 접속 중이면 Field가 들고 있는 인벤토리 사본을 다시 읽게 한다. 그러지 않으면 재접속 전까지 보이지 않는다.
        if (result == OpsResult.Ok)
            await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Refresh, WorldId = request.WorldId, CharacterId = request.CharacterId });
        return await AuditAsync(actor, "item-grant", reason,
            $"world={request.WorldId} item={request.ItemCode} quantity={request.Quantity} requestId={request.RequestId}",
            result, 0, request.CharacterId);
    }

    private static String MaintenanceNotice(MaintenanceState state)
        => String.IsNullOrWhiteSpace(state.Message) ? "서버 점검이 시작됩니다." : state.Message;

    private static OpsResult Map(Int32 characterServiceResult) => (CharacterServiceResult)characterServiceResult switch
    {
        CharacterServiceResult.None => OpsResult.Ok,
        CharacterServiceResult.NotFound => OpsResult.NotFound,
        CharacterServiceResult.InvalidRequest => OpsResult.InvalidRequest,
        _ => OpsResult.Unavailable,
    };

    private async Task<OpsResult> AuditAsync(String actor, String action, String reason, String detail, OpsResult result,
        Int64 accountId = 0, Int64 characterId = 0)
    {
        await _audit.WriteAsync(new OpsAuditEntry
        {
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Actor = actor,
            Action = action,
            TargetAccountId = accountId,
            TargetCharacterId = characterId,
            Reason = reason,
            Detail = detail,
            Result = result.ToString(),
        });
        _logger.LogInformation("[Ops] Actor={Actor} Action={Action} Account={AccountId} Character={CharacterId} Result={Result} Detail={Detail}",
            actor, action, accountId, characterId, result, detail);
        return result;
    }
}

public enum OpsResult
{
    Ok = 0,
    InvalidRequest = 1,
    NotFound = 2,
    Unavailable = 3,
}
