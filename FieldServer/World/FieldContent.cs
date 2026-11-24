using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// 같은 Field 안의 두 사람이 진행 중인 거래.
///
/// 거래에 "서로 가까이 있어야 한다"는 제약을 걸었으므로 두 사람은 반드시 같은 Field에 있다.
/// 그래서 세션을 Redis에 나눠 둘 이유가 없고, 로직 스레드가 잠금 없이 다룰 수 있다.
///
/// 상태 기계는 네 칸이다: 신청 → 수락 → (각자 제안·확정) → 성사.
/// <b>제안이 바뀌면 양쪽 확정이 함께 풀린다.</b> 그러지 않으면 "상대가 확정한 뒤 몰래 바꾸기"가 통한다.
/// </summary>
public sealed class TradeSession
{
    public required string TradeId { get; init; }
    public required long LeftCharacterId { get; init; }
    public required long RightCharacterId { get; init; }

    public bool Accepted { get; set; }

    /// <summary>
    /// 양쪽 확정이 끝나 DBWorker 정산이 나간 상태. 정산은 루프 밖에서 끝나므로 그 사이 들어온
    /// 확정·제안을 받아 주면 같은 거래가 두 번 정산된다. 이 동안은 어떤 명령도 받지 않는다.
    /// </summary>
    public bool Settling { get; set; }
    public long LeftItemId { get; private set; }
    public long LeftGold { get; private set; }
    public bool LeftConfirmed { get; private set; }
    public long RightItemId { get; private set; }
    public long RightGold { get; private set; }
    public bool RightConfirmed { get; private set; }

    public bool Involves(long characterId) => characterId == LeftCharacterId || characterId == RightCharacterId;
    public long PartnerOf(long characterId) => characterId == LeftCharacterId ? RightCharacterId : LeftCharacterId;
    public bool BothConfirmed => LeftConfirmed && RightConfirmed;

    public void Offer(long characterId, long itemId, long gold)
    {
        if (characterId == LeftCharacterId)
        {
            LeftItemId = itemId;
            LeftGold = gold;
        }
        else
        {
            RightItemId = itemId;
            RightGold = gold;
        }

        // 제안이 바뀌면 확정은 처음부터 다시 받는다.
        LeftConfirmed = false;
        RightConfirmed = false;
    }

    public void Confirm(long characterId)
    {
        if (characterId == LeftCharacterId)
        {
            LeftConfirmed = true;
        }
        else
        {
            RightConfirmed = true;
        }
    }

    /// <summary>
    /// DBWorker 정산 요청. CommandId는 <b>거래 세션마다 하나</b>(<see cref="TradeId"/>)라서, 응답을 못 받아 다시 보낼 때 같은 번호가 나간다.
    /// 두 사람의 writer lease(주인·epoch)를 함께 실어 낡은 Field의 정산을 DBWorker가 거절하게 한다.
    /// </summary>
    public TradeSettleRequestData ToSettleRequest(int worldId, PlayerState? left, PlayerState? right) => new()
    {
        WorldId = worldId,
        CommandId = TradeId,
        LeftCharacterId = LeftCharacterId,
        LeftOwnerId = left?.OwnerId ?? string.Empty,
        LeftOwnerEpoch = left?.OwnerEpoch ?? 0,
        LeftCharacterItemId = LeftItemId,
        LeftGold = LeftGold,
        RightCharacterId = RightCharacterId,
        RightOwnerId = right?.OwnerId ?? string.Empty,
        RightOwnerEpoch = right?.OwnerEpoch ?? 0,
        RightCharacterItemId = RightItemId,
        RightGold = RightGold,
    };

    /// <summary>이 캐릭터가 보는 화면. 내 쪽과 상대 쪽을 나눠 담는다.</summary>
    public TradeStateNotice ViewFor(long characterId, string partnerName, EconomyResult result, bool closed)
    {
        var mine = characterId == LeftCharacterId;
        return new TradeStateNotice
        {
            Result = (short)result,
            PartnerName = partnerName,
            Accepted = Accepted,
            MyItemId = mine ? LeftItemId : RightItemId,
            MyGold = mine ? LeftGold : RightGold,
            MyConfirmed = mine ? LeftConfirmed : RightConfirmed,
            PartnerItemId = mine ? RightItemId : LeftItemId,
            PartnerGold = mine ? RightGold : LeftGold,
            PartnerConfirmed = mine ? RightConfirmed : LeftConfirmed,
            Closed = closed,
        };
    }
}
