using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;

namespace LoginServer.Application.Services;

/// <summary>
/// "지금 이 계정이 서비스를 이용할 수 있는가"를 한 곳에서 판정한다.
///
/// 로그인과 입장 두 곳에서 같은 질문을 하므로 규칙을 한 군데 둔다. 로그인만 막으면
/// 점검 직전에 로그인해 둔 클라이언트가 그대로 들어오고, 입장만 막으면 정지된 계정이
/// 캐릭터 목록까지는 계속 본다.
/// </summary>
public class ServiceGate
{
    private readonly IOpsStore _ops;
    private readonly IAccountSanctionRepository _sanctions;

    public ServiceGate(IOpsStore ops, IAccountSanctionRepository sanctions)
    {
        _ops = ops;
        _sanctions = sanctions;
    }

    /// <summary>계정을 알기 전에 부른다. 화이트리스트가 비어 있는 점검이면 여기서 바로 막힌다.</summary>
    public async Task<ErrorCode> CheckBeforeIdentityAsync()
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        return maintenance.Enabled && maintenance.AllowedAccountIds.Count == 0 ? ErrorCode.ServerMaintenance : ErrorCode.None;
    }

    public async Task<ErrorCode> CheckAsync(Int64 accountId)
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        if (!maintenance.Allows(accountId))
        {
            return ErrorCode.ServerMaintenance;
        }

        var sanction = await _sanctions.FindAsync(accountId);
        return sanction is not null && sanction.IsActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            ? ErrorCode.AccountSanctioned : ErrorCode.None;
    }
}
