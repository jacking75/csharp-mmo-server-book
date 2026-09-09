using System.Threading.Tasks;
using LoginServer.Domain;
using SharedProtocol;

namespace LoginServer.Application.Ports;

/// <summary>
/// 점검 상태와 운영 명령 방송(O05). Redis에 두는 이유는 LoginServer·Gateway가 여러 대여도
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

/// <summary>GM 행위 감사 로그(O05). 게임 로그와 같은 Log DB에 있지만 표와 보존 정책은 다르다.</summary>
public interface IOpsAuditLog
{
    Task WriteAsync(OpsAuditEntry entry);
}

/// <summary>GM 명령이 Game DB에 닿는 통로. CharacterInfoServer를 거쳐 월드별 DBWorker로 간다.</summary>
public interface IGmClient
{
    Task<CharacterServiceResponse<GmCharacterData>> CharacterAsync(int worldId, long characterId);
    Task<CharacterServiceResponse<object>> GrantItemAsync(GmItemGrantRequest request);
}
