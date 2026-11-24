using System;
using System.Threading.Tasks;
using LoginServer.Domain;
using SharedProtocol;

namespace LoginServer.Application.Services;

// 서버 상태: 점검과 공지.
public partial class OpsService
{
    public Task<MaintenanceState> GetMaintenanceAsync() => _ops.GetMaintenanceAsync();

    public async Task<OpsResult> SetMaintenanceAsync(String actor, MaintenanceState state, String reason)
    {
        await _ops.SetMaintenanceAsync(state);

        // 점검을 켜면 그 사실을 접속자에게도 알린다. 알리지 않고 끊으면 장애와 구분되지 않는다.
        if (state.Enabled)
        {
            await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, Message = MaintenanceNotice(state) });
        }

        return await AuditAsync(actor, "maintenance", reason,
            $"enabled={state.Enabled} allowed={state.AllowedAccountIds.Count}", OpsResult.Ok);
    }

    public async Task<OpsResult> NoticeAsync(String actor, Int32 worldId, String message)
    {
        if (String.IsNullOrWhiteSpace(message) || message.Length > 200)
        {
            return await RejectedAsync(actor, "notice");
        }

        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, WorldId = worldId, Message = message });
        return await AuditAsync(actor, "notice", String.Empty, $"world={worldId} receivers={receivers} message={message}", OpsResult.Ok);
    }

    private static String MaintenanceNotice(MaintenanceState state)
        => String.IsNullOrWhiteSpace(state.Message) ? "서버 점검이 시작됩니다." : state.Message;
}
