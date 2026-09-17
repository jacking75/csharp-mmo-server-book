namespace SharedWorld;

/// <summary>맵과 함께 버전 관리하는 비전투 NPC. 판매 가격은 Master DB가 결정한다.</summary>
public sealed class TownService
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Visual { get; set; } = string.Empty;
    public string Dialogue { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public float Radius { get; set; } = 192;
    public bool GivesQuests { get; set; }
    public int[] Stock { get; set; } = [];

    public bool InRange(float x, float y)
        => float.IsFinite(x) && float.IsFinite(y) && (x - X) * (x - X) + (y - Y) * (y - Y) <= Radius * Radius;

    public static TownService? Find(int id)
        => MapCatalog.MapIds.SelectMany(mapId => MapCatalog.TryGet(mapId, out var map) ? map.Services : [])
            .SingleOrDefault(service => service.Id == id);
}
