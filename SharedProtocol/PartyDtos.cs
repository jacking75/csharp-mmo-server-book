using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>파티 명령(C02). 클라이언트가 보낼 수 있는 것은 이 여섯 가지뿐이다.</summary>
public enum PartyCommand : byte
{
    Invite = 0,
    Accept = 1,
    Decline = 2,
    Leave = 3,
    Kick = 4,
    Disband = 5,
}

public enum PartyResult : short
{
    None = 0,
    InvalidRequest = 1,
    NotFound = 2,
    AlreadyInParty = 3,
    Full = 4,
    NotLeader = 5,
    TargetOffline = 6,
    Unavailable = 7,
}

/// <summary>
/// 파티 상태를 서버 사이로 나르는 통로(C02).
///
/// 파티원은 여러 Field·여러 Gateway에 흩어져 있다. 상태의 주인은 Redis 한 곳이고,
/// "바뀌었다"는 사실만 이 버스로 방송한다. 각 Gateway는 자기 세션 중 그 파티원에게만 내보낸다.
/// </summary>
public static class PartyBusChannel
{
    public const string Name = "mmorpg:party";
}

public sealed class PartyBroadcast
{
    /// <summary>state = 목록이 바뀌었다, invite = 초대가 왔다, disband = 해산했다.</summary>
    public string Kind { get; set; } = string.Empty;

    public int WorldId { get; set; }
    public string PartyId { get; set; } = string.Empty;

    /// <summary>초대에서만 쓴다. 이 캐릭터에게만 간다.</summary>
    public long TargetCharacterId { get; set; }

    public string InviterName { get; set; } = string.Empty;
    public PartyStateData State { get; set; } = new();
}

public sealed class PartyMemberData
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class PartyStateData
{
    public string PartyId { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public long LeaderCharacterId { get; set; }
    public List<PartyMemberData> Members { get; set; } = [];
}

/// <summary>
/// 이 캐릭터와 경험치를 나눌 사람들을 Field에 알려 준다(C02).
///
/// Field는 Redis를 보지 않는다. 파티가 바뀔 때마다 Gateway가 그 캐릭터를 쥐고 있는 Field에 밀어 넣고,
/// Field는 처치 보상 요청에 그 목록을 실어 보낸다.
/// </summary>
public sealed class FieldPartyRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public List<long> MemberCharacterIds { get; set; } = [];
}
