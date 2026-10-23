namespace SharedProtocol;

/// <summary>
/// 운영 명령을 서버 사이로 나르는 통로. LoginServer의 운영 API가 발행하고 Gateway가 받는다.
///
/// 접속 중인 사람에게 하는 일(공지·강제 종료·좌표 이동)은 그 세션을 쥐고 있는 Gateway만 할 수 있는데,
/// LoginServer는 어느 Gateway가 그 세션을 쥐고 있는지 모른다. 그래서 명령을 방송하고 주인이 집어 간다.
/// 전달 보장은 없다 — Redis Pub/Sub는 그 순간 붙어 있는 구독자에게만 간다. 운영 명령에는 그것으로 충분하다.
/// </summary>
public static class OpsChannel
{
    public const string Name = "mmorpg:ops";
}

public static class OpsCommandKind
{
    /// <summary>월드(또는 전 월드) 방송. <see cref="OpsCommand.Message"/>가 본문이다.</summary>
    public const string Notice = "notice";

    /// <summary>계정 강제 접속 종료.</summary>
    public const string Kick = "kick";

    /// <summary>캐릭터를 지정한 좌표로 옮긴다.</summary>
    public const string Teleport = "teleport";

    /// <summary>
    /// GM이 DB를 직접 바꿨으니 Field가 들고 있는 사본을 다시 읽으라고 알린다.
    /// 이것이 없으면 지급한 아이템이 재접속 전까지 화면에 나타나지 않는다 — CS 문의가 두 번 오는 자리다.
    /// </summary>
    public const string Refresh = "refresh";
}

public sealed class OpsCommand
{
    public string Kind { get; set; } = string.Empty;

    /// <summary>0이면 전 월드다.</summary>
    public int WorldId { get; set; }

    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public string Message { get; set; } = string.Empty;
    public int MapId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
}

/// <summary>GM 아이템 지급. RequestId로 멱등하다 — 같은 지급을 두 번 눌러도 한 번만 들어간다.</summary>
public sealed class GmItemGrantRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public int ItemCode { get; set; }
    public int Quantity { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// 캐릭터를 다른 계정으로 옮긴다. 계정 이관은 CS 문의 중에서도 되돌리기 어려운 축이라
/// 요청에 <see cref="RequestId"/> 를 둔다 — 같은 이관을 두 번 눌러도 한 번만 일어난다.
/// </summary>
public sealed class GmCharacterTransferRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }

    /// <summary>받는 계정. 지금 주인과 같으면 거절한다.</summary>
    public long TargetAccountId { get; set; }

    public string Reason { get; set; } = string.Empty;
}

public sealed class GmCharacterRequest
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
}

/// <summary>CS 문의 하나를 처리하는 데 필요한 최소한. 여기 없는 값은 게임 로그에서 본다.</summary>
public sealed class GmCharacterData
{
    public long CharacterId { get; set; }
    public long AccountId { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public int Level { get; set; }
    public long Exp { get; set; }
    public long Gold { get; set; }
    public int MapId { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public int Hp { get; set; }

    /// <summary>지금 어느 Field가 이 캐릭터의 writer lease를 쥐고 있는가. 비어 있으면 접속 중이 아니다.</summary>
    public string OwnerId { get; set; } = string.Empty;
    public int ItemCount { get; set; }
}

/// <summary>
/// 사람답지 않은 조작을 봤다. Field 가 올리고 DBWorker 가 Log DB 에 쌓는다.
///
/// 이것은 <b>제재가 아니라 관찰</b>이다. 같은 캐릭터의 같은 신호는 새 줄이 아니라 횟수가 는다 —
/// 검토할 목록이 같은 이야기로 가득 차면 목록으로서 쓸모가 없어진다.
/// </summary>
public sealed class AnomalyReportRequest
{
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public long CharacterId { get; set; }

    /// <summary>신호의 종류. <c>input-cadence</c>·<c>kill-rate</c>·<c>invalid-attack</c>.</summary>
    public string Kind { get; set; } = string.Empty;
}

/// <summary>검토 목록의 한 줄.</summary>
public sealed class AnomalyReportEntry
{
    public long ReportId { get; set; }
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int Occurrences { get; set; }
    public long FirstSeenAtUnixMs { get; set; }
    public long LastSeenAtUnixMs { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ReviewedBy { get; set; } = string.Empty;
    public long ReviewedAtUnixMs { get; set; }
    public string ReviewNote { get; set; } = string.Empty;
}

/// <summary>검토 결과. 사람이 내리는 결정이고, 그 결정만이 제재로 이어진다.</summary>
public static class AnomalyReviewDecision
{
    /// <summary>보고 넘긴다. 오탐이거나 아직 판단할 자료가 모자란 경우다.</summary>
    public const string Dismiss = "dismiss";

    /// <summary>제재한다. 계정 정지로 이어지고, 접속 중이면 그 자리에서 끊긴다.</summary>
    public const string Sanction = "sanction";
}

/// <summary>검토 한 건을 처리한다.</summary>
public sealed class AnomalyReviewRequest
{
    public long ReportId { get; set; }
    public string Decision { get; set; } = string.Empty;

    /// <summary>제재할 때의 정지 기간(분). 0이면 무기한이다. 제재에서는 반드시 적어야 한다 - 빠뜨린 값이 무기한으로 읽히지 않게 null을 거절한다.</summary>
    public int? BanMinutes { get; set; }

    public string Note { get; set; } = string.Empty;
}
