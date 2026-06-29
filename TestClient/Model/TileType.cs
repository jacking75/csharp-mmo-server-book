namespace TestClient.Model;

/// <summary>
/// 타일 한 칸의 종류. 바닥과 연속 지형(벽·절벽)을 다룬다.
/// 나무·바위처럼 개별 개체는 타일이 아니라 <see cref="MapObject"/>로 배치한다.
/// </summary>
public enum TileType : ushort
{
    /// <summary>빈 칸.</summary>
    None = 0,

    // --- 바닥(걸을 수 있음) ---
    Grass,   // 잔디
    Dirt,    // 흙
    Road,    // 길
    Sand,    // 모래
    Floor,   // 실내 바닥

    // --- 지형(막힘) ---
    Water,   // 물
    Cliff,   // 절벽/낭떠러지
    Wall,    // 벽
}

public static class TileTypeExtensions
{
    /// <summary>이 타일이 캐릭터의 이동을 막는지 여부.</summary>
    public static bool BlocksMovement(this TileType type) => type switch
    {
        TileType.Water => true,
        TileType.Cliff => true,
        TileType.Wall => true,
        _ => false,
    };
}
