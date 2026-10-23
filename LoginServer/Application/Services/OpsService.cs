using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Application.Services;

/// <summary>
/// 라이브 운영 도구의 유스케이스. 점검·공지·GM 명령·제재가 전부 여기를 지난다.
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
    private readonly IAnomalyReview _anomalies;
    private readonly IGameEventLookup _gameEvents;
    private readonly ILogger<OpsService> _logger;

    public OpsService(IOpsStore ops, IAccountSanctionRepository sanctions, IOpsAuditLog audit, IGmClient gm,
        IAnomalyReview anomalies, IGameEventLookup gameEvents, ILogger<OpsService> logger)
    {
        _ops = ops;
        _sanctions = sanctions;
        _audit = audit;
        _gm = gm;
        _anomalies = anomalies;
        _gameEvents = gameEvents;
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
        if (String.IsNullOrWhiteSpace(message) || message.Length > 200) return await RejectedAsync(actor, "notice");
        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, WorldId = worldId, Message = message });
        return await AuditAsync(actor, "notice", String.Empty, $"world={worldId} receivers={receivers} message={message}", OpsResult.Ok);
    }

    public async Task<OpsResult> KickAsync(String actor, Int64 accountId, String reason)
    {
        if (accountId <= 0) return await RejectedAsync(actor, "kick");
        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Kick, AccountId = accountId });
        return await AuditAsync(actor, "kick", reason, $"receivers={receivers}", OpsResult.Ok, accountId);
    }

    public async Task<OpsResult> TeleportAsync(String actor, Int32 worldId, Int64 characterId, Int32 mapId, Single x, Single y, String reason)
    {
        if (worldId <= 0 || characterId <= 0 || mapId <= 0) return await RejectedAsync(actor, "teleport", 0, characterId);
        var receivers = await _ops.PublishAsync(new OpsCommand
        {
            Kind = OpsCommandKind.Teleport, WorldId = worldId, CharacterId = characterId, MapId = mapId, X = x, Y = y
        });
        return await AuditAsync(actor, "teleport", reason, $"world={worldId} map={mapId} x={x} y={y} receivers={receivers}",
            OpsResult.Ok, 0, characterId);
    }

    /// <summary>계정을 정지한다. <paramref name="minutes"/>가 0이면 무기한이다. 음수(요청에서 기간을 빠뜨린 경우)는 거절한다.</summary>
    public async Task<OpsResult> BanAsync(String actor, Int64 accountId, Int32 minutes, String reason)
    {
        if (accountId <= 0 || minutes < 0) return await RejectedAsync(actor, "ban", accountId);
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
        if (accountId <= 0) return await RejectedAsync(actor, "unban");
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
            return await RejectedAsync(actor, "item-grant", 0, request.CharacterId);
        var response = await _gm.GrantItemAsync(request);
        var result = Map(response.Result);
        // 접속 중이면 Field가 들고 있는 인벤토리 사본을 다시 읽게 한다. 그러지 않으면 재접속 전까지 보이지 않는다.
        if (result == OpsResult.Ok)
            await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Refresh, WorldId = request.WorldId, CharacterId = request.CharacterId });
        return await AuditAsync(actor, "item-grant", reason,
            $"world={request.WorldId} item={request.ItemCode} quantity={request.Quantity} requestId={request.RequestId}",
            result, 0, request.CharacterId);
    }

    /// <summary>
    /// 잃은 아이템을 되돌려 준다.
    ///
    /// <b>근거가 있어야만 복구한다.</b> 게임 로그의 "잃음" 한 줄을 찾아 그 아이템과 수량을 그대로
    /// 지급한다 — 운영자가 부르는 대로 지급하면 그 경로가 시간이 지나 아이템 복사 통로가 된다.
    /// 지급 자체는 GM 지급(<see cref="GrantItemAsync"/>)과 같은 길을 탄다. 같은 RequestId 로 두 번
    /// 눌러도 한 번만 들어가고, 인벤토리 상한도 그대로 지켜진다.
    /// </summary>
    public async Task<OpsResult> RestoreItemAsync(String actor, OpsItemRestore request, String reason)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || request.EventId <= 0)
            return await RejectedAsync(actor, "item-restore", 0, request.CharacterId);

        var lost = await _gameEvents.FindAsync(request.EventId);
        if (lost is null || lost.EventType != GameEventType.ItemLoss
            || lost.CharacterId != request.CharacterId || lost.WorldId != request.WorldId)
            return await AuditAsync(actor, "item-restore", reason, $"event={request.EventId} — no matching loss record",
                OpsResult.NotFound, 0, request.CharacterId);

        var itemCode = (Int32)lost.IntA;
        var quantity = (Int32)lost.IntB;
        if (itemCode <= 0 || quantity is < 1 or > 100)
            return await AuditAsync(actor, "item-restore", reason, $"event={request.EventId} item={itemCode} quantity={quantity} — out of range",
                OpsResult.InvalidRequest, 0, request.CharacterId);

        var restoreRequestId = RestoreRequestId(request.WorldId, request.EventId);
        var response = await _gm.GrantItemAsync(new GmItemGrantRequest
        {
            WorldId = request.WorldId, RequestId = restoreRequestId, CharacterId = request.CharacterId,
            ItemCode = itemCode, Quantity = quantity, Reason = $"restore:{request.EventId}",
        });
        var result = Map(response.Result);
        if (result == OpsResult.Ok)
            await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Refresh, WorldId = request.WorldId, CharacterId = request.CharacterId });
        return await AuditAsync(actor, "item-restore", reason,
            $"event={request.EventId} item={itemCode} quantity={quantity} requestId={restoreRequestId}",
            result, 0, request.CharacterId);
    }

    private static String RestoreRequestId(Int32 worldId, Int64 eventId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"restore:{worldId}:{eventId}"));
        return new Guid(hash.AsSpan(0, 16)).ToString("N");
    }

    /// <summary>
    /// 캐릭터를 다른 계정으로 옮긴다.
    ///
    /// 접속 중이면 거절된다. 그 판정은 DBWorker 가 writer lease 로 하고, 여기서는 그 결과를 그대로 옮긴다 —
    /// 접속 여부를 이쪽에서 따로 물으면 물어본 순간과 바꾸는 순간 사이에 틈이 생긴다.
    /// </summary>
    public async Task<OpsResult> TransferCharacterAsync(String actor, GmCharacterTransferRequest request, String reason)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || request.TargetAccountId <= 0
            || !Guid.TryParseExact(request.RequestId, "N", out _))
            return await RejectedAsync(actor, "character-transfer", request.TargetAccountId, request.CharacterId);

        var response = await _gm.TransferCharacterAsync(request);
        var result = Map(response.Result);
        return await AuditAsync(actor, "character-transfer", reason,
            $"world={request.WorldId} target={request.TargetAccountId} requestId={request.RequestId}",
            result, request.TargetAccountId, request.CharacterId);
    }

    /// <summary>검토를 기다리는 관찰 기록. 기본은 아직 아무도 보지 않은 것들이다.</summary>
    public Task<IReadOnlyList<AnomalyReportEntry>> AnomalyListAsync(String status, Int32 limit)
        => _anomalies.ListAsync(String.IsNullOrWhiteSpace(status) ? "pending" : status, limit <= 0 ? 50 : limit);

    /// <summary>
    /// 관찰 기록 하나를 검토한다. <b>제재는 여기서만 일어난다</b> —
    /// 탐지는 여전히 아무것도 막지 않고, 사람이 이 호출을 해야 계정이 정지된다.
    ///
    /// 제재를 고르면 계정 정지(<see cref="BanAsync"/>)와 같은 길을 탄다. 따로 만들지 않는 이유는
    /// 제재의 결과가 한 곳에만 남아야 나중에 "왜 막혔나"를 한 번에 볼 수 있기 때문이다.
    /// </summary>
    public async Task<OpsResult> AnomalyReviewAsync(String actor, AnomalyReviewRequest request)
    {
        var isSanction = String.Equals(request.Decision, AnomalyReviewDecision.Sanction, StringComparison.Ordinal);
        // 제재는 정지 기간을 명시해야 한다. 기간을 빠뜨린 요청이 무기한 정지가 되지 않게 한다.
        if (request.ReportId <= 0 || (request.Note?.Length ?? 0) > 200
            || (isSanction && request.BanMinutes is null or < 0)
            || (!isSanction && !String.Equals(request.Decision, AnomalyReviewDecision.Dismiss, StringComparison.Ordinal)))
            return await RejectedAsync(actor, "anomaly-review");

        var report = await _anomalies.FindAsync(request.ReportId);
        if (report is null) return OpsResult.NotFound;

        var note = request.Note ?? String.Empty;
        var status = isSanction ? "sanctioned" : "dismissed";
        if (!await _anomalies.ReviewAsync(request.ReportId, status, actor, note)) return OpsResult.NotFound;

        if (isSanction)
        {
            // 제재의 사유에는 어떤 신호를 보고 내린 결정인지를 남긴다. 나중에 임계값을 다시 정할 때의 재료다.
            var reason = String.IsNullOrWhiteSpace(note) ? $"anomaly:{report.Kind}" : $"anomaly:{report.Kind} {note}";
            await BanAsync(actor, report.AccountId, request.BanMinutes!.Value, reason);
        }

        return await AuditAsync(actor, "anomaly-review", note,
            $"report={request.ReportId} kind={report.Kind} occurrences={report.Occurrences} decision={status} banMinutes={request.BanMinutes}",
            OpsResult.Ok, report.AccountId, report.CharacterId);
    }

    private static String MaintenanceNotice(MaintenanceState state)
        => String.IsNullOrWhiteSpace(state.Message) ? "서버 점검이 시작됩니다." : state.Message;

    private static OpsResult Map(Int32 characterServiceResult) => (CharacterServiceResult)characterServiceResult switch
    {
        CharacterServiceResult.None => OpsResult.Ok,
        CharacterServiceResult.NotFound => OpsResult.NotFound,
        CharacterServiceResult.InvalidRequest => OpsResult.InvalidRequest,
        // 접속 중이라 지금은 옮길 수 없다. "안 됨"이 아니라 "지금은 안 됨"이라 따로 구분한다.
        CharacterServiceResult.Busy => OpsResult.Busy,
        _ => OpsResult.Unavailable,
    };

    /// <summary>검증에서 거절한 요청도 남긴다. "누가 무엇을 시도했나"는 성공한 것만으로는 답할 수 없다.</summary>
    private Task<OpsResult> RejectedAsync(String actor, String action, Int64 accountId = 0, Int64 characterId = 0)
        => AuditAsync(actor, action, String.Empty, "rejected: invalid request", OpsResult.InvalidRequest, accountId, characterId);

    /// <summary>
    /// 인증에 실패한 호출. 행위자 헤더는 인증되지 않은 주장이므로 감사의 행위자 칸에는 쓰지 않고 상세에만 적는다.
    /// 응답 코드는 호출자가 정한다(401) - 여기서는 기록만 한다.
    /// </summary>
    public Task AuditDeniedAsync(String claimedActor, String method, String path, String remoteAddress)
    {
        var detail = $"claimed={claimedActor} {method} {path} from={remoteAddress}";
        return AuditAsync("(unauthenticated)", "auth-denied", String.Empty, detail.Length > 250 ? detail[..250] : detail, OpsResult.Unauthorized);
    }

    /// <summary>상태를 바꾸지 않는 조회도 누가 봤는지 남긴다.</summary>
    public Task AuditReadAsync(String actor, String action, String detail)
        => AuditAsync(actor, action, String.Empty, detail, OpsResult.Ok);

    private async Task<OpsResult> AuditAsync(String actor, String action, String reason, String detail, OpsResult result,
        Int64 accountId = 0, Int64 characterId = 0)
    {
        var written = await _audit.WriteAsync(new OpsAuditEntry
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
        if (!written)
        {
            // 명령은 이미 나갔다. 감사 줄만 없는 상태이므로 운영자가 알아야 한다 - 성공 응답으로 덮지 않는다.
            _logger.LogError("[Ops] Audit write failed. Actor={Actor} Action={Action} Result={Result}", actor, action, result);
            if (result == OpsResult.Ok) result = OpsResult.AuditFailed;
        }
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

    /// <summary>지금은 할 수 없다. 캐릭터가 접속 중이라 계정 이관이 거절된 경우다.</summary>
    Busy = 4,

    /// <summary>호출자를 인증하지 못했다. 감사 로그에만 쓰이고 응답은 HTTP 401이다.</summary>
    Unauthorized = 5,

    /// <summary>명령은 실행됐지만 감사 기록을 남기지 못했다. 같은 명령을 다시 보내지 말고 운영 로그에서 확인한다.</summary>
    AuditFailed = 6,
}

/// <summary>잃은 아이템을 되돌려 달라는 요청. 근거가 되는 게임 로그 줄 번호를 함께 받는다.</summary>
public sealed class OpsItemRestore
{
    public Int32 WorldId { get; set; }
    public Int64 CharacterId { get; set; }

    /// <summary>게임 로그(GameEvent)의 줄 번호. 그 줄이 이 캐릭터의 "잃음"이어야 복구한다.</summary>
    public Int64 EventId { get; set; }

    public String RequestId { get; set; } = String.Empty;
}
