using System.Collections.Generic;

namespace SharedProtocol;

public enum RankingBoard : byte
{
    Level = 0,
    Kills = 1,
}

/// <summary>
/// 랭킹(C06). Redis Sorted Set 이 주인이다.
///
/// DB 로 하면 순위 질의가 매번 전체 정렬이 되고, 그 질의가 게임 트랜잭션과 같은 자원을 다툰다.
/// Sorted Set 은 갱신도 조회도 로그 시간이고, 잃어도 다음 갱신에서 되살아나는 파생 자료다.
/// </summary>
public static class RankingKeys
{
    public static string Board(int worldId, RankingBoard board) => $"ranking:{worldId}:{(byte)board}";

    /// <summary>주기 스냅샷. 실시간 순위가 계속 흔들리는 것을 막고 "몇 시 기준"을 보여 주기 위한 사본이다.</summary>
    public static string Snapshot(int worldId, RankingBoard board) => $"ranking-snapshot:{worldId}:{(byte)board}";

    /// <summary>스냅샷을 뜬 시각(Unix ms).</summary>
    public static string SnapshotTime(int worldId, RankingBoard board) => $"ranking-snapshot-at:{worldId}:{(byte)board}";
}

public sealed class RankingEntryData
{
    public int Rank { get; set; }
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public long Score { get; set; }
}

public sealed class RankingListData
{
    public List<RankingEntryData> Entries { get; set; } = [];

    /// <summary>스냅샷을 뜬 시각. 0이면 실시간 값이다.</summary>
    public long SnapshotAtUnixMs { get; set; }

    /// <summary>요청한 캐릭터의 순위. 목록 밖이면 0이다.</summary>
    public int MyRank { get; set; }
}
