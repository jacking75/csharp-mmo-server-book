namespace SharedWorld;

/// <summary>
/// 아이템 한 개(CharacterItem 행)의 번호. <b>모든 월드에서 유일하다.</b>
///
/// 상위 비트에 월드 번호를, 하위 40비트에 그 월드 게임 DB가 내주는 일련번호(<c>ItemIdSequence</c>)를 넣는다.
/// 게임 DB는 월드마다 따로라 일련번호는 월드 안에서만 유일하고, 월드 번호가 그것을 전체에서 유일하게 만든다.
/// 월드 하나가 쓸 수 있는 번호는 약 1조 개다.
///
/// 번호를 DB의 자동 증가에 맡기지 않는 이유는 Field가 <b>DB 응답 전에</b> 아이템을 가방에 넣기 때문이다.
/// Field는 번호 구간을 미리 받아 두고(<c>ItemIdPool</c>) 새 아이템에 붙인 뒤, 그 번호 그대로 DB에 넣으라고 보낸다.
/// </summary>
public static class ItemIds
{
    public const int SequenceBits = 40;
    public const long MaxSequence = (1L << SequenceBits) - 1;

    /// <summary>부호 비트를 뺀 나머지가 월드 번호 자리다.</summary>
    public const int MaxWorldId = (1 << (63 - SequenceBits)) - 1;

    public static long Compose(int worldId, long sequence) => ((long)worldId << SequenceBits) | sequence;

    public static int WorldOf(long itemId) => (int)(itemId >> SequenceBits);

    public static long SequenceOf(long itemId) => itemId & MaxSequence;

    public static bool ValidWorld(int worldId) => worldId is > 0 and <= MaxWorldId;
}
