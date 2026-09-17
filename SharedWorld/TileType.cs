namespace SharedWorld;

/// <summary>
/// 바닥 한 칸의 종류. 걸을 수 있는 바닥과 이동을 막는 연속 지형(물·절벽·벽)을 함께 다룬다.
/// 나무·집처럼 개별 개체는 타일이 아니라 <see cref="MapObjectPlacement"/>로 배치한다.
/// </summary>
public enum TileType : byte
{
    // --- 바닥(걸을 수 있음) ---
    Grass,    // 잔디
    Dirt,     // 흙길
    Road,     // 큰길
    Sand,     // 모래
    Farmland, // 밭
    Floor,    // 마을 광장 석재 바닥
    Bridge,   // 다리

    // --- 지형(막힘) ---
    Water,    // 물
    Cliff,    // 절벽/산
    Wall,     // 벽
    Cave,     // 동굴 바닥
    Lava,     // 용암: 피해 규칙 없이 이동만 막는다.
    Snow,     // 눈
    Swamp,    // 늪: 별도 감속 규칙 없이 걸을 수 있다.
}

public static class TileTypeExtensions
{
    /// <summary>이 타일이 캐릭터의 이동을 막는지 여부.</summary>
    public static bool BlocksMovement(this TileType tile) => tile is TileType.Water or TileType.Cliff or TileType.Wall or TileType.Lava;
}
