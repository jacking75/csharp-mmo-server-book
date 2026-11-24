using MemoryPack;

namespace SharedProtocol;

// 6단계 콘텐츠 패킷. Messages.cs 와 규약은 같다 — 모든 멤버에 [MemoryPackOrder] 를 붙이고,
// 새 필드는 끝 번호로만 더한다. 파일을 나눈 이유는 Messages.cs 가 이미 충분히 길어서다.
//
// 기능마다 요청 패킷을 하나로 묶고 Command 바이트로 가른다. 조작 하나에 패킷 하나를 두면
// 번호만 수십 개로 늘고, 클라이언트·서버 양쪽에 같은 모양의 처리기가 반복된다.

/// <summary>친구·길드 명령. 대상은 닉네임 또는 길드 이름이다.</summary>
[MemoryPackable]
public partial class SocialCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public byte Command { get; set; }
    [MemoryPackOrder(4)] public string Target { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class SocialEntry
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public string Name { get; set; } = string.Empty;
    [MemoryPackOrder(2)] public int Level { get; set; }
    [MemoryPackOrder(3)] public bool Online { get; set; }

    /// <summary>길드원일 때만 쓴다. 0 = 일반, 1 = 임원, 2 = 길드장.</summary>
    [MemoryPackOrder(4)] public int MemberRank { get; set; }
}

/// <summary>친구 목록과 길드 상태. 둘 중 하나만 바뀌어도 전체를 다시 보낸다.</summary>
[MemoryPackable]
public partial class SocialStateResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public SocialEntry[] Friends { get; set; } = [];
    [MemoryPackOrder(5)] public long GuildId { get; set; }
    [MemoryPackOrder(6)] public string GuildName { get; set; } = string.Empty;
    [MemoryPackOrder(7)] public long GuildLeaderCharacterId { get; set; }
    [MemoryPackOrder(8)] public SocialEntry[] GuildMembers { get; set; } = [];
}

/// <summary>상점 매매. 가격은 서버가 정한다 — 클라이언트가 보낸 값은 쓰지 않는다.</summary>
[MemoryPackable]
public partial class ShopCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public byte Command { get; set; }
    [MemoryPackOrder(5)] public int ItemCode { get; set; }
    [MemoryPackOrder(6)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(7)] public int Quantity { get; set; }
    [MemoryPackOrder(8)] public int ServiceId { get; set; }
}

[MemoryPackable]
public partial class ShopCommandResponse : PacketBase
{
    [MemoryPackOrder(6)] public byte Command { get; set; }
    [MemoryPackOrder(7)] public int ServiceId { get; set; }
    [MemoryPackOrder(8)] public ShopEntry[] Entries { get; set; } = [];
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long Gold { get; set; }
}

/// <summary>
/// 서버가 먼저 반영해 보여 준 결과를 되돌렸다. 처치 보상·장비 교체·버리기·상점 매매는 DB에 쓰기 전에 화면에 먼저 나가므로,
/// DB가 끝내 거절하면 이 알림 뒤에 되돌린 값(CharacterProgress·EquipmentInventoryResponse)이 따라온다.
/// </summary>
[MemoryPackable]
public partial class EconomyRollbackNotice : PacketBase
{
    [MemoryPackOrder(3)] public byte Kind { get; set; }
    /// <summary>클라이언트가 보낸 명령의 CommandId. 처치 보상이면 비어 있다.</summary>
    [MemoryPackOrder(4)] public string CommandId { get; set; } = string.Empty;
    /// <summary>처치 보상이면 그 NPC. 아니면 0이다.</summary>
    [MemoryPackOrder(5)] public long NpcId { get; set; }
    [MemoryPackOrder(6)] public short Result { get; set; }
}

public enum EconomyRollbackKind : byte
{
    KillReward = 0,
    Equipment = 1,
    Discard = 2,
    Shop = 3,
}

[MemoryPackable]
public partial class MailListRequest : PacketBase { }

[MemoryPackable]
public partial class MailEntry
{
    [MemoryPackOrder(0)] public long MailId { get; set; }
    [MemoryPackOrder(1)] public string SenderName { get; set; } = string.Empty;
    [MemoryPackOrder(2)] public string Title { get; set; } = string.Empty;
    [MemoryPackOrder(3)] public string Body { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public int ItemCode { get; set; }
    [MemoryPackOrder(5)] public int ItemQuantity { get; set; }
    [MemoryPackOrder(6)] public long Gold { get; set; }
    [MemoryPackOrder(7)] public long SentAtUnixMs { get; set; }
    [MemoryPackOrder(8)] public long ExpiresAtUnixMs { get; set; }
}

[MemoryPackable]
public partial class MailListResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public MailEntry[] Mails { get; set; } = [];
}

[MemoryPackable]
public partial class MailClaimRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public long MailId { get; set; }
}

[MemoryPackable]
public partial class MailClaimResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long MailId { get; set; }
    [MemoryPackOrder(6)] public long Gold { get; set; }
}

/// <summary>거래 명령. 제안이 바뀌면 양쪽 확정이 함께 풀린다.</summary>
[MemoryPackable]
public partial class TradeCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public byte Command { get; set; }
    [MemoryPackOrder(4)] public string Target { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(6)] public long Gold { get; set; }
}

/// <summary>거래 상태. 내 쪽과 상대 쪽을 나눠 담아 클라이언트가 그대로 그릴 수 있게 한다.</summary>
[MemoryPackable]
public partial class TradeStateNotice : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string PartnerName { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public bool Accepted { get; set; }
    [MemoryPackOrder(6)] public long MyItemId { get; set; }
    [MemoryPackOrder(7)] public long MyGold { get; set; }
    [MemoryPackOrder(8)] public bool MyConfirmed { get; set; }
    [MemoryPackOrder(9)] public long PartnerItemId { get; set; }
    [MemoryPackOrder(10)] public long PartnerGold { get; set; }
    [MemoryPackOrder(11)] public bool PartnerConfirmed { get; set; }

    /// <summary>true 면 거래가 성사되거나 취소되어 세션이 사라졌다.</summary>
    [MemoryPackOrder(12)] public bool Closed { get; set; }
}

/// <summary>퀘스트 명령.</summary>
[MemoryPackable]
public partial class QuestCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public byte Command { get; set; }
    [MemoryPackOrder(5)] public int QuestId { get; set; }
    [MemoryPackOrder(6)] public int ServiceId { get; set; }
}

[MemoryPackable]
public partial class QuestEntry
{
    [MemoryPackOrder(0)] public int QuestId { get; set; }
    [MemoryPackOrder(1)] public string Name { get; set; } = string.Empty;
    [MemoryPackOrder(2)] public int TargetId { get; set; }
    [MemoryPackOrder(3)] public int TargetCount { get; set; }
    [MemoryPackOrder(4)] public int RequiredLevel { get; set; }
    [MemoryPackOrder(5)] public int RewardExp { get; set; }
    [MemoryPackOrder(6)] public int RewardGold { get; set; }
    [MemoryPackOrder(7)] public int RewardItemCode { get; set; }
    [MemoryPackOrder(8)] public int Progress { get; set; }

    /// <summary>0 = 진행 중, 1 = 완료 가능, 2 = 보상 받음, -1 = 아직 수락하지 않음.</summary>
    [MemoryPackOrder(9)] public int Status { get; set; }
    [MemoryPackOrder(10)] public string RewardItemName { get; set; } = string.Empty;
    [MemoryPackOrder(11)] public string RewardItemType { get; set; } = string.Empty;
    [MemoryPackOrder(12)] public int RewardItemImage { get; set; }
}

[MemoryPackable]
public partial class QuestListResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public QuestEntry[] Quests { get; set; } = [];
}

[MemoryPackable]
public partial class QuestCommandResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public int QuestId { get; set; }
    [MemoryPackOrder(6)] public int Status { get; set; }
    [MemoryPackOrder(7)] public int Progress { get; set; }
}

/// <summary>랭킹 조회.</summary>
[MemoryPackable]
public partial class RankingRequest : PacketBase
{
    [MemoryPackOrder(3)] public byte Board { get; set; }

    /// <summary>true 면 주기 스냅샷을, false 면 실시간 값을 본다.</summary>
    [MemoryPackOrder(4)] public bool Snapshot { get; set; }

    [MemoryPackOrder(5)] public int Offset { get; set; }
    [MemoryPackOrder(6)] public int Count { get; set; }
}

[MemoryPackable]
public partial class RankingEntry
{
    [MemoryPackOrder(0)] public int Rank { get; set; }
    [MemoryPackOrder(1)] public long CharacterId { get; set; }
    [MemoryPackOrder(2)] public string Name { get; set; } = string.Empty;
    [MemoryPackOrder(3)] public long Score { get; set; }
}

[MemoryPackable]
public partial class RankingResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public byte Board { get; set; }
    [MemoryPackOrder(5)] public RankingEntry[] Entries { get; set; } = [];
    [MemoryPackOrder(6)] public long SnapshotAtUnixMs { get; set; }
    [MemoryPackOrder(7)] public int MyRank { get; set; }
}

[MemoryPackable]
public partial class ShopEntry
{
    [MemoryPackOrder(0)] public int Code { get; set; }
    [MemoryPackOrder(1)] public string Name { get; set; } = string.Empty;
    [MemoryPackOrder(2)] public string Type { get; set; } = string.Empty;
    [MemoryPackOrder(3)] public int ResourceVariant { get; set; }
    [MemoryPackOrder(4)] public int Price { get; set; }
    [MemoryPackOrder(5)] public int LimitLevel { get; set; }
    [MemoryPackOrder(6)] public int Attack { get; set; }
    [MemoryPackOrder(7)] public int Defence { get; set; }
    [MemoryPackOrder(8)] public int Rarity { get; set; }
    [MemoryPackOrder(9)] public bool CanBuy { get; set; }
}
