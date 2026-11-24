using System;
using System.Threading.Tasks;
using LoginServer.Domain;
using SharedProtocol;

namespace LoginServer.Application.Services;

// 계정: 강제 종료와 제재.
public partial class OpsService
{
    public async Task<OpsResult> KickAsync(String actor, Int64 accountId, String reason)
    {
        if (accountId <= 0)
        {
            return await RejectedAsync(actor, "kick");
        }

        var receivers = await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Kick, AccountId = accountId });
        return await AuditAsync(actor, "kick", reason, $"receivers={receivers}", OpsResult.Ok, accountId);
    }

    /// <summary>계정을 정지한다. <paramref name="minutes"/>가 0이면 무기한이다. 음수(요청에서 기간을 빠뜨린 경우)는 거절한다.</summary>
    public async Task<OpsResult> BanAsync(String actor, Int64 accountId, Int32 minutes, String reason)
    {
        if (accountId <= 0 || minutes < 0)
        {
            return await RejectedAsync(actor, "ban", accountId);
        }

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
        if (accountId <= 0)
        {
            return await RejectedAsync(actor, "unban");
        }

        await _sanctions.RemoveAsync(accountId);
        return await AuditAsync(actor, "unban", reason, String.Empty, OpsResult.Ok, accountId);
    }

    public Task<AccountSanction> FindSanctionAsync(Int64 accountId) => _sanctions.FindAsync(accountId);
}
