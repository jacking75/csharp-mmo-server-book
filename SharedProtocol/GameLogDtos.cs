using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>
/// 게임 로그 한 줄(O06). 표를 사건 종류마다 나누지 않고 한 장으로 둔 것은 의도한 선택이다 —
/// 사건이 늘 때마다 스키마를 바꾸지 않아도 되고, BI 질의가 대부분 "기간 × 종류"로 시작하기 때문이다.
/// 대신 숫자 세 칸의 뜻이 종류마다 다르므로, 그 뜻은 <see cref="GameEventType"/> 옆에 적어 둔다.
/// </summary>
public sealed class GameEventRecord
{
    public string EventType { get; set; } = string.Empty;
    public long OccurredAtUnixMs { get; set; }
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public long IntA { get; set; }
    public long IntB { get; set; }
    public long IntC { get; set; }

    /// <summary>사람이 읽을 짧은 덧말. 개인 정보·토큰은 넣지 않는다.</summary>
    public string Detail { get; set; } = string.Empty;
}

public sealed class GameLogAppendRequest
{
    public int WorldId { get; set; }
    public List<GameEventRecord> Events { get; set; } = [];
}

/// <summary>
/// 적재하는 사건의 종류와 숫자 칸의 뜻. 로그로 답할 질문을 먼저 정하고 그에 필요한 것만 남겼다(O06).
/// </summary>
public static class GameEventType
{
    /// <summary>접속. DAU와 동시접속 곡선의 원본이다.</summary>
    public const string Login = "login";

    /// <summary>종료. IntA=접속 유지 시간(초). 이탈률과 세션 길이가 여기서 나온다.</summary>
    public const string Logout = "logout";

    /// <summary>레벨업. IntA=새 레벨. 레벨 구간별 이탈률의 원본이다.</summary>
    public const string LevelUp = "level_up";

    /// <summary>아이템 획득. IntA=아이템 코드, IntB=수량, Detail=획득 경로.</summary>
    public const string ItemGain = "item_gain";

    /// <summary>아이템 소모·폐기. IntA=아이템 코드, IntB=수량, Detail=사유.</summary>
    public const string ItemLoss = "item_loss";

    /// <summary>재화 변동. IntA=변화량(부호 있음), IntB=변동 뒤 잔액. 재화 인플레이션을 여기서 본다.</summary>
    public const string CurrencyChange = "currency";

    /// <summary>NPC 처치. IntA=NPC 종류, IntB=경험치, IntC=골드. 시간당 처치 수 이상치 판정에 쓴다(S05).</summary>
    public const string NpcKill = "npc_kill";

    /// <summary>스킬 사용. IntA=스킬 ID. 스킬별 사용 빈도가 밸런싱의 근거다.</summary>
    public const string SkillUse = "skill_use";

    /// <summary>사망. IntA=죽인 NPC ID.</summary>
    public const string Death = "death";
}
