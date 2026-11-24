using System.Collections.Generic;

namespace SharedProtocol;

public enum ShopCommand : byte
{
    Buy = 0,
    Sell = 1,
    List = 2,
}

public enum EconomyResult : short
{
    None = 0,
    InvalidRequest = 1,
    NotFound = 2,
    NotEnoughGold = 3,
    InventoryFull = 4,
    NotTradable = 5,
    Equipped = 6,
    AlreadyClaimed = 7,
    Expired = 8,
    Unavailable = 9,
    PartnerBusy = 10,
    NotConfirmed = 11,
    RequestConflict = 12,
    /// <summary>더한 골드가 한계를 넘는다. 재시도해도 같으므로 클라이언트는 같은 요청을 다시 보내지 않는다.</summary>
    GoldLimit = 13,
}

// ---- 상점 -----------------------------------------------------------------------------

/// <summary>
/// 상점 거래 한 건. <c>Item.Price</c> 가 값의 원본이다 — 클라이언트가 보낸 가격은 믿지 않는다.
/// CommandId 가 멱등 키다. 같은 구매를 두 번 눌러도 한 번만 나간다.
/// </summary>
public sealed class ShopCommandRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public byte Command { get; set; }

    /// <summary>구매할 아이템 코드. 판매에서는 쓰지 않는다.</summary>
    public int ItemCode { get; set; }

    /// <summary>판매할 인벤토리 칸. 구매에서는 쓰지 않는다.</summary>
    public long CharacterItemId { get; set; }

    public int Quantity { get; set; } = 1;
    public int ServiceId { get; set; }

    /// <summary>
    /// 구매로 새로 만들 칸의 번호. Field가 구매를 메모리에 먼저 반영하며 붙인 번호이고, DBWorker는 이 번호 그대로 넣는다.
    /// 칸 수는 수량을 스택 상한으로 나눈 것과 같아야 한다. 판매에서는 비어 있다.
    /// </summary>
    public List<long> NewItemIds { get; set; } = [];
}

public sealed class ShopResultData
{
    public ShopEntry[] Entries { get; set; } = [];
    public long Gold { get; set; }
    public int ItemCode { get; set; }
    public int Quantity { get; set; }
}

// ---- 우편 -----------------------------------------------------------------------------

public sealed class MailListRequestData
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
}

public sealed class MailEntryData
{
    public long MailId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public int ItemCode { get; set; }
    public int ItemQuantity { get; set; }
    public long Gold { get; set; }
    public long SentAtUnixMs { get; set; }
    public long ExpiresAtUnixMs { get; set; }
}

public sealed class MailListData
{
    public List<MailEntryData> Mails { get; set; } = [];
}

public sealed class MailClaimRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public long MailId { get; set; }
}

/// <summary>운영 도구·시스템이 우편을 보낸다. 사람끼리 보내는 우편은 만들지 않았다.</summary>
public sealed class MailSendRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public int ItemCode { get; set; }
    public int ItemQuantity { get; set; }
    public long Gold { get; set; }
    public int ExpiresInDays { get; set; } = 30;
}

// ---- 거래 -----------------------------------------------------------------------------

public enum TradeCommand : byte
{
    Request = 0,
    Accept = 1,
    Offer = 2,
    Confirm = 3,
    Cancel = 4,
}

/// <summary>
/// 거래 성사. 두 캐릭터의 아이템·골드를 <b>한 트랜잭션</b>에서 맞바꾼다.
///
/// 거래는 아이템 복사 버그의 온상이다. 막는 장치는 넷이다 —
/// 양쪽이 각자 확정해야 성사되고(2단계 확인), 교환은 한 트랜잭션이며, CommandId 로 멱등하고,
/// 두 캐릭터 모두 요청한 Field 가 지금 writer lease 를 쥐고 있어야 한다(OwnerId·OwnerEpoch·시한).
/// 제안이 바뀌면 확정은 둘 다 풀린다. 그러지 않으면 "확정 직후 몰래 바꾸기"가 통한다.
///
/// CommandId 는 거래 세션마다 하나다. 응답이 유실돼 Field 가 같은 정산을 다시 보내도 영수증이 첫 결과를 재생한다.
/// </summary>
public sealed class TradeSettleRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;

    public long LeftCharacterId { get; set; }
    public string LeftOwnerId { get; set; } = string.Empty;
    public long LeftOwnerEpoch { get; set; }
    public long LeftCharacterItemId { get; set; }
    public long LeftGold { get; set; }

    public long RightCharacterId { get; set; }
    public string RightOwnerId { get; set; } = string.Empty;
    public long RightOwnerEpoch { get; set; }
    public long RightCharacterItemId { get; set; }
    public long RightGold { get; set; }
}

/// <summary>
/// 거래 진행 상태. <b>Field 프로세스의 메모리에 둔다.</b>
///
/// 파티와 달리 Redis 를 쓰지 않는 이유는 거래에 "서로 가까이 있어야 한다"는 제약을 걸었기 때문이다.
/// 가까이 있다는 것은 곧 같은 Field 라는 뜻이고, 그러면 상태를 나눠 가질 이유가 없다.
/// 그 대가로 맵을 넘는 거래는 할 수 없다 — 대부분의 상용 게임과 같은 선택이다.
/// </summary>
public sealed class TradeSessionData
{
    public string TradeId { get; set; } = string.Empty;
    public long LeftCharacterId { get; set; }
    public long RightCharacterId { get; set; }

    /// <summary>false 면 아직 상대가 수락하지 않았다.</summary>
    public bool Accepted { get; set; }

    public long LeftItemId { get; set; }
    public long LeftGold { get; set; }
    public bool LeftConfirmed { get; set; }

    public long RightItemId { get; set; }
    public long RightGold { get; set; }
    public bool RightConfirmed { get; set; }
}
