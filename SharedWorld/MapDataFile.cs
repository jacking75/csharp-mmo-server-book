using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharedWorld;

/// <summary>
/// 맵 한 장의 파일 형식.
///
/// 예전에는 맵이 C# 코드였다(<c>VillageMap.Build()</c> 안의 칠하기·배치 호출). 그래서 지형을 한 칸
/// 고치려면 프로그래머가 코드를 고치고 다시 배포해야 했다. 지금은 이 파일이 원본이다.
///
/// 바닥을 글자 격자로 두는 것이 요점이다. 전용 에디터 없이도 텍스트 편집기에서 눈으로 보고 고칠 수 있고,
/// diff 가 그대로 "어디를 바꿨는지"를 보여 준다. 오브젝트는 좌표 목록이라 마찬가지다.
///
/// 통행 격자(<see cref="MapDefinition.Blocked"/>)는 파일에 담지 않는다. 지형과 오브젝트 콜리전에서
/// 항상 다시 구울 수 있고, 담아 두면 그것이 자료와 어긋나는 순간 아무도 알아채지 못한다.
/// </summary>
public sealed class MapDataFile
{
    public int MapId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int TileSize { get; set; } = 64;
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }

    /// <summary>글자 한 개가 바닥 한 칸이다. 줄 수가 높이, 줄 길이가 너비다.</summary>
    public List<string> Tiles { get; set; } = [];

    public List<MapObjectEntry> Objects { get; set; } = [];
    public List<TownService> Services { get; set; } = [];
    public List<MapPortalEntry> Portals { get; set; } = [];

    /// <summary>
    /// 인스턴스 맵인가.
    ///
    /// 보통 맵은 들어가는 사람의 채널을 그대로 따라간다 — 1채널 마을에 있던 사람은 1채널 들판으로 간다.
    /// 인스턴스 맵은 그렇지 않다. 같은 파티끼리만 같은 인스턴스에 들어가고, 다른 파티는 빈 인스턴스를 받는다.
    /// 채널을 고르는 규칙만 다를 뿐 실체는 똑같은 "같은 맵의 여러 Field"다 — 그래서 새 장치를 만들지 않았다.
    /// </summary>
    public bool Instanced { get; set; }

    /// <summary>바닥 글자표. 파일을 읽는 사람이 legend 를 찾아 헤매지 않도록 형식 안에 둔다.</summary>
    public static IReadOnlyDictionary<char, TileType> Legend { get; } = new Dictionary<char, TileType>
    {
        ['G'] = TileType.Grass,
        ['D'] = TileType.Dirt,
        ['R'] = TileType.Road,
        ['S'] = TileType.Sand,
        ['F'] = TileType.Farmland,
        ['L'] = TileType.Floor,
        ['B'] = TileType.Bridge,
        ['W'] = TileType.Water,
        ['C'] = TileType.Cliff,
        ['X'] = TileType.Wall,
        ['V'] = TileType.Cave,
        ['A'] = TileType.Lava,
        ['N'] = TileType.Snow,
        ['M'] = TileType.Swamp,
    };

    private static readonly IReadOnlyDictionary<TileType, char> Symbols =
        Legend.ToDictionary(pair => pair.Value, pair => pair.Key);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static MapDataFile Read(string path)
        => JsonSerializer.Deserialize<MapDataFile>(File.ReadAllText(path), SerializerOptions)
           ?? throw new InvalidOperationException($"맵 자료를 읽을 수 없다: {path}");

    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));

    /// <summary>파일 내용을 서버·클라이언트가 쓰는 맵으로 굽는다. 통행 격자는 여기서 다시 계산된다.</summary>
    public MapDefinition ToDefinition()
    {
        var (width, height) = MeasureTiles();

        var builder = new MapBuilder(width, height, TileType.Grass);
        PaintTiles(builder, width, height);
        foreach (var entry in Objects)
        {
            builder.Place(entry.Type, entry.X, entry.Y);
        }

        var map = builder.Build(MapId, Name, TileSize, SpawnX, SpawnY, Instanced,
            [.. Portals.Select(portal => new PortalDefinition(portal.X, portal.Y, portal.Width, portal.Height,
                portal.TargetMapId, portal.TargetX, portal.TargetY))]);

        VerifyServices(map);
        return map with { Services = Services.ToArray() };
    }

    /// <summary>바닥 격자의 너비·높이. 비어 있거나 줄마다 길이가 다르면 던진다.</summary>
    private (int Width, int Height) MeasureTiles()
    {
        if (Tiles.Count == 0)
        {
            throw new InvalidOperationException($"맵 {MapId}: 바닥 자료가 비어 있다.");
        }

        var height = Tiles.Count;
        var width = Tiles[0].Length;
        if (Tiles.FindIndex(row => row.Length != width) is var badRow and >= 0)
        {
            throw new InvalidOperationException(
                $"맵 {MapId}: 줄마다 길이가 다르다. 첫 줄은 {width}칸인데 {badRow + 1}번째 줄은 {Tiles[badRow].Length}칸이다.");
        }

        return (width, height);
    }

    private void PaintTiles(MapBuilder builder, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!Legend.TryGetValue(Tiles[y][x], out var tile))
                {
                    throw new InvalidOperationException($"맵 {MapId}: 모르는 바닥 글자 '{Tiles[y][x]}' ({x}, {y})");
                }

                builder.FillArea(x, y, x, y, tile);
            }
        }
    }

    private void VerifyServices(MapDefinition map)
    {
        foreach (var service in Services)
        {
            if (service.Id <= 0 || string.IsNullOrWhiteSpace(service.Name) || string.IsNullOrWhiteSpace(service.Dialogue)
                || !float.IsFinite(service.X) || !float.IsFinite(service.Y) || !float.IsFinite(service.Radius)
                || service.Radius is <= 0 or > 256 || service.Stock.Distinct().Count() != service.Stock.Length
                || !map.IsTileWalkable((int)MathF.Floor(service.X / TileSize), (int)MathF.Floor(service.Y / TileSize)))
            {
                throw new InvalidOperationException($"맵 {MapId}: 서비스 NPC {service.Id} 배치가 잘못되었다.");
            }
        }

        if (Services.Select(service => service.Id).Distinct().Count() != Services.Count)
        {
            throw new InvalidOperationException($"맵 {MapId}: 서비스 NPC ID가 중복되었다.");
        }
    }

    /// <summary>이미 구워진 맵을 파일 형식으로 되돌린다. 코드로 만들던 맵을 파일로 옮길 때 한 번 쓴다.</summary>
    public static MapDataFile From(MapDefinition map) => new()
    {
        MapId = map.MapId,
        Name = map.Name,
        TileSize = map.TileSize,
        SpawnX = map.SpawnX,
        SpawnY = map.SpawnY,
        Instanced = map.Instanced,
        Services = [.. map.Services],
        Tiles = [.. Enumerable.Range(0, map.Height).Select(y =>
            new string([.. Enumerable.Range(0, map.Width).Select(x => Symbols[map.Tiles[y * map.Width + x]])]))],
        Objects = [.. map.Objects.Select(item => new MapObjectEntry { Type = item.Type, X = item.TileX, Y = item.TileY })],
        Portals = [.. map.Portals.Select(portal => new MapPortalEntry
        {
            X = portal.X, Y = portal.Y, Width = portal.Width, Height = portal.Height,
            TargetMapId = portal.TargetMapId, TargetX = portal.TargetX, TargetY = portal.TargetY,
        })],
    };
}

public sealed class MapObjectEntry
{
    public MapObjectType Type { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class MapPortalEntry
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public int TargetMapId { get; set; }
    public float TargetX { get; set; }
    public float TargetY { get; set; }
}
