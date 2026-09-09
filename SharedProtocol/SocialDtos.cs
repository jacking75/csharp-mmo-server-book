using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>친구·길드 명령(C03). 대상은 닉네임 또는 길드 이름이다.</summary>
public enum SocialCommand : byte
{
    FriendAdd = 0,
    FriendRemove = 1,
    FriendList = 2,
    GuildCreate = 3,
    GuildJoin = 4,
    GuildLeave = 5,
    GuildKick = 6,
    GuildList = 7,
}

public enum SocialResult : short
{
    None = 0,
    InvalidRequest = 1,
    NotFound = 2,
    AlreadyExists = 3,
    NotLeader = 4,
    Full = 5,
    Unavailable = 6,
}

// ---- DBWorker 내부 계약 ---------------------------------------------------------------------

public sealed class SocialCommandRequestData
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
    public byte Command { get; set; }

    /// <summary>친구 닉네임 또는 길드 이름.</summary>
    public string Target { get; set; } = string.Empty;
}

public sealed class FriendEntryData
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Level { get; set; }
}

public sealed class GuildMemberEntryData
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Level { get; set; }

    /// <summary>0 = 일반, 1 = 임원, 2 = 길드장.</summary>
    public int MemberRank { get; set; }
}

/// <summary>친구 목록과 길드 상태를 한 번에 돌려준다. 클라이언트는 필요한 쪽만 쓴다.</summary>
public sealed class SocialStateData
{
    public List<FriendEntryData> Friends { get; set; } = [];
    public long GuildId { get; set; }
    public string GuildName { get; set; } = string.Empty;
    public long GuildLeaderCharacterId { get; set; }
    public List<GuildMemberEntryData> GuildMembers { get; set; } = [];
}

/// <summary>
/// 접속 상태(C03). Redis 가 주인이다 — 순간 상태라 DB 에 두면 프로세스가 죽을 때마다 거짓말이 남는다.
/// Gateway 가 입장·퇴장 때 갱신하고, 목록 조회가 이 값을 읽어 붙인다.
/// </summary>
public static class OnlineKeys
{
    public static string Character(int worldId, long characterId) => $"online-character:{worldId}:{characterId}";

    /// <summary>
    /// 닉네임으로 접속 중인 캐릭터를 찾는 색인(C02). 파티 초대처럼 <b>다른 Gateway 에 붙은 사람</b>을
    /// 이름으로 지목하는 명령이 이 색인을 쓴다. Gateway 의 세션 목록은 자기 프로세스 것만 알기 때문이다.
    /// </summary>
    public static string Nickname(int worldId, string nickname) => $"online-nick:{worldId}:{nickname}";
}
