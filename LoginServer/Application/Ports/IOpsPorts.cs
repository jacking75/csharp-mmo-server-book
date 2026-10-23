using System.Collections.Generic;
using System.Threading.Tasks;
using LoginServer.Domain;
using SharedProtocol;

namespace LoginServer.Application.Ports;

/// <summary>
/// 점검 상태와 운영 명령 방송. Redis에 두는 이유는 LoginServer·Gateway가 여러 대여도
/// 같은 점검 상태를 보고, 접속자에게 하는 명령이 세션을 쥔 Gateway까지 닿아야 하기 때문이다.
/// </summary>
public interface IOpsStore
{
    Task<MaintenanceState> GetMaintenanceAsync();
    Task SetMaintenanceAsync(MaintenanceState state);

    /// <summary>운영 명령을 방송한다. 받을 Gateway가 없어도 실패로 보지 않는다.</summary>
    Task<long> PublishAsync(OpsCommand command);
}

public interface IAccountSanctionRepository
{
    /// <summary>제재가 없으면 null이다.</summary>
    Task<AccountSanction> FindAsync(long accountId);

    Task UpsertAsync(AccountSanction sanction);
    Task RemoveAsync(long accountId);
}

/// <summary>GM 행위 감사 로그. 게임 로그와 같은 Log DB에 있지만 표와 보존 정책은 다르다.</summary>
public interface IOpsAuditLog
{
    /// <summary>감사 한 줄을 쓴다. 쓰지 못하면 false다 - 호출자가 운영자에게 알려야 한다.</summary>
    Task<bool> WriteAsync(OpsAuditEntry entry);
}

/// <summary>
/// 치팅 관찰 기록을 읽고 결정을 적는 통로.
///
/// 이 포트가 존재하는 것 자체가 치팅 탐지에 조치 경로를 붙이면서 달라진 점이다 — 그때는 "봤다"가 지표와 로그로만 남았고,
/// 그것을 사람이 볼 목록도, 그 목록에서 내린 결정을 남길 자리도 없었다.
/// </summary>
public interface IAnomalyReview
{
    /// <param name="status">비우면 전부. 보통은 <c>pending</c> 만 본다.</param>
    Task<IReadOnlyList<AnomalyReportEntry>> ListAsync(string status, int limit);

    Task<AnomalyReportEntry> FindAsync(long reportId);

    Task<bool> ReviewAsync(long reportId, string status, string reviewedBy, string note);
}

/// <summary>GM 명령이 Game DB에 닿는 통로. CharacterInfoServer를 거쳐 월드별 DBWorker로 간다.</summary>
public interface IGmClient
{
    Task<CharacterServiceResponse<GmCharacterData>> CharacterAsync(int worldId, long characterId);
    Task<CharacterServiceResponse<object>> GrantItemAsync(GmItemGrantRequest request);

    /// <summary>캐릭터의 주인 계정을 바꾼다.</summary>
    Task<CharacterServiceResponse<object>> TransferCharacterAsync(GmCharacterTransferRequest request);
}

/// <summary>
/// 게임 로그를 되짚는 통로. 아이템 복구가 "무엇을 잃었는가"를 여기서 확인한다 —
/// 운영자가 말한 대로 지급하면 그 경로가 곧 아이템 복사 통로가 되므로, 잃은 기록이 있어야만 복구한다.
/// </summary>
public interface IGameEventLookup
{
    /// <summary>그 사건 한 줄. 없으면 null 이다.</summary>
    Task<GameEventRecord> FindAsync(long eventId);
}
