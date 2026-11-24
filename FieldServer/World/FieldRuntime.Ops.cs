using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

// ---- Gateway·운영 도구가 밀어 넣는 상태 변경 ----------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// GM이 DB를 직접 바꿨다. 인벤토리 사본을 다시 읽어 클라이언트에도 보낸다.
    /// Field는 인벤토리를 메모리에 들고 있으므로, 이 경로가 없으면 지급한 아이템이 재접속 전까지 보이지 않는다.
    /// </summary>
    public Task<bool> RefreshInventoryAsync(FieldRefreshRequest request, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId)
            {
                done(false);
                return;
            }

            // 경제 요청 줄의 다음 차례에 읽는다. 이 캐릭터의 요청이 떠 있지 않을 때 읽어야 읽은 값이 확인된 상태와 같은 시점의 것이다.
            CharacterServiceResponse<EquipmentStateData>? loaded = null;
            EnqueueEconomy(new EconomyJob
            {
                Id = $"ops-refresh:{Guid.NewGuid():N}",
                Player = player,
                ResyncOnFailure = false,
                Send = finish => _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment =>
                {
                    loaded = equipment;
                    finish(equipment is { Result: 0, Data: not null } ? JobOutcome.Succeeded : JobOutcome.Rejected, equipment.Result);
                }),
                Succeeded = () =>
                {
                    DropInvalid(player, player.ResetConfirmedInventory(loaded!.Data!, Rules));
                    ShowEconomy(player, appearance: true);
                    _logger.LogInformation("Inventory refreshed by ops. Character={CharacterId}", player.Admission.CharacterId);
                    done(IsCurrent(request.AdmissionId, player));
                },
                Rejected = _ => done(false),
            });
        }, token);

    /// <summary>
    /// 이 캐릭터의 파티 명단을 갈아 끼운다. 처치 보상 때 경험치를 나눌 대상을 고르는 근거다.
    /// </summary>
    public Task<bool> SetPartyAsync(FieldPartyRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId)
            {
                return false;
            }

            player.SetPartyMembers(request.MemberCharacterIds);
            return true;
        }, token);

    /// <summary>
    /// 운영 명령으로 캐릭터를 옮긴다. 맵은 그대로 두고 좌표만 바꾼다.
    /// 걸을 수 없는 칸으로는 옮기지 않는다 — GM 실수 한 번으로 캐릭터가 벽 안에 갇히면 그것을 푸는 도구가 또 필요해진다.
    /// </summary>
    public Task<bool> TeleportAsync(FieldTeleportRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId
                || player.MapId != request.MapId || player.Transferring
                || !MapCatalog.IsWalkable(request.MapId, request.X, request.Y))
            {
                return false;
            }

            player.MoveTo(request.X, request.Y);
            _world.Reposition(player);
            _logger.LogInformation("Ops teleport applied. Character={CharacterId} Map={MapId} X={X} Y={Y}",
                player.Admission.CharacterId, request.MapId, request.X, request.Y);
            return true;
        }, token);
}
