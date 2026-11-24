using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using SharedProtocol;

namespace LoginServer.Application.Services;

// 캐릭터·아이템 GM 명령: 텔레포트·조회·지급·복구·이관.
public partial class OpsService
{
    public async Task<OpsResult> TeleportAsync(String actor, Int32 worldId, Int64 characterId, Int32 mapId, Single x, Single y,
        String reason)
    {
        if (worldId <= 0 || characterId <= 0 || mapId <= 0)
        {
            return await RejectedAsync(actor, "teleport", 0, characterId);
        }

        var receivers = await _ops.PublishAsync(new OpsCommand
        {
            Kind = OpsCommandKind.Teleport,
            WorldId = worldId,
            CharacterId = characterId,
            MapId = mapId,
            X = x,
            Y = y
        });

        return await AuditAsync(actor, "teleport", reason, $"world={worldId} map={mapId} x={x} y={y} receivers={receivers}",
            OpsResult.Ok, 0, characterId);
    }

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
        {
            return await RejectedAsync(actor, "item-grant", 0, request.CharacterId);
        }

        var response = await _gm.GrantItemAsync(request);
        var result = Map(response.Result);
        if (result == OpsResult.Ok)
        {
            await PublishRefreshAsync(request.WorldId, request.CharacterId);
        }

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
        {
            return await RejectedAsync(actor, "item-restore", 0, request.CharacterId);
        }

        var lost = await _gameEvents.FindAsync(request.EventId);
        if (lost is null || lost.EventType != GameEventType.ItemLoss
            || lost.CharacterId != request.CharacterId || lost.WorldId != request.WorldId)
        {
            return await AuditAsync(actor, "item-restore", reason, $"event={request.EventId} — no matching loss record",
                OpsResult.NotFound, 0, request.CharacterId);
        }

        var itemCode = (Int32)lost.IntA;
        var quantity = (Int32)lost.IntB;
        if (itemCode <= 0 || quantity is < 1 or > 100)
        {
            return await AuditAsync(actor, "item-restore", reason,
                $"event={request.EventId} item={itemCode} quantity={quantity} — out of range",
                OpsResult.InvalidRequest, 0, request.CharacterId);
        }

        var restoreRequestId = RestoreRequestId(request.WorldId, request.EventId);
        var response = await _gm.GrantItemAsync(new GmItemGrantRequest
        {
            WorldId = request.WorldId,
            RequestId = restoreRequestId,
            CharacterId = request.CharacterId,
            ItemCode = itemCode,
            Quantity = quantity,
            Reason = $"restore:{request.EventId}",
        });

        var result = Map(response.Result);
        if (result == OpsResult.Ok)
        {
            await PublishRefreshAsync(request.WorldId, request.CharacterId);
        }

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
        {
            return await RejectedAsync(actor, "character-transfer", request.TargetAccountId, request.CharacterId);
        }

        var response = await _gm.TransferCharacterAsync(request);
        var result = Map(response.Result);

        return await AuditAsync(actor, "character-transfer", reason,
            $"world={request.WorldId} target={request.TargetAccountId} requestId={request.RequestId}",
            result, request.TargetAccountId, request.CharacterId);
    }

    // 접속 중이면 Field가 들고 있는 인벤토리 사본을 다시 읽게 한다. 그러지 않으면 재접속 전까지 보이지 않는다.
    private Task<long> PublishRefreshAsync(Int32 worldId, Int64 characterId)
        => _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Refresh, WorldId = worldId, CharacterId = characterId });

    private static OpsResult Map(Int32 characterServiceResult) => (CharacterServiceResult)characterServiceResult switch
    {
        CharacterServiceResult.None => OpsResult.Ok,
        CharacterServiceResult.NotFound => OpsResult.NotFound,
        CharacterServiceResult.InvalidRequest => OpsResult.InvalidRequest,
        // 접속 중이라 지금은 옮길 수 없다. "안 됨"이 아니라 "지금은 안 됨"이라 따로 구분한다.
        CharacterServiceResult.Busy => OpsResult.Busy,
        _ => OpsResult.Unavailable,
    };
}
