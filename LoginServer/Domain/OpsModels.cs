using System.Collections.Generic;

namespace LoginServer.Domain;

/// <summary>
/// 점검 모드(O05). 켜져 있으면 로그인과 입장이 막힌다.
/// 화이트리스트가 있는 이유는 점검 중에도 개발자·QA는 들어가 확인해야 하기 때문이다 —
/// 아무도 못 들어가는 점검은 "고쳤는지" 확인할 방법이 없다.
/// </summary>
public sealed class MaintenanceState
{
    public bool Enabled { get; set; }

    /// <summary>클라이언트에 보여 줄 안내. 비어 있으면 클라이언트가 기본 문구를 쓴다.</summary>
    public string Message { get; set; } = string.Empty;

    public List<long> AllowedAccountIds { get; set; } = new();

    public bool Allows(long accountId) => !Enabled || AllowedAccountIds.Contains(accountId);
}

/// <summary>계정 제재(O05). 계정마다 살아 있는 제재는 하나다.</summary>
public sealed class AccountSanction
{
    public const string Ban = "ban";

    public long AccountId { get; set; }
    public string Kind { get; set; } = Ban;
    public string Reason { get; set; } = string.Empty;
    public string IssuedBy { get; set; } = string.Empty;
    public long IssuedAtUnixMs { get; set; }

    /// <summary>0이면 무기한이다.</summary>
    public long EndsAtUnixMs { get; set; }

    public bool IsActive(long nowUnixMs) => EndsAtUnixMs == 0 || EndsAtUnixMs > nowUnixMs;
}

/// <summary>
/// GM 행위 한 줄(O05). 운영 도구에서 감사 로그는 부가 기능이 아니라 존재 이유의 절반이다 —
/// "누가 이 아이템을 줬는가"에 답하지 못하는 지급 기능은 그 자체가 사고다.
/// </summary>
public sealed class OpsAuditEntry
{
    public long OccurredAtUnixMs { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public long TargetAccountId { get; set; }
    public long TargetCharacterId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
}
