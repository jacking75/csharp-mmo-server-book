namespace SharedWorld;

/// <summary>
/// 이 프로세스가 아는 맵 전부.
///
/// 예전에는 맵이 코드였다 — <c>VillageMap.Build()</c> 안의 칠하기·배치 호출이 원본이라, 지형 한 칸을
/// 고치려면 프로그래머가 코드를 고치고 다시 배포해야 했다. 지금은 <c>data/maps/*.json</c> 이 원본이다.
///
/// 처음 쓰일 때 한 번 읽고 그대로 들고 있는다. 맵 자료는 기동 중에 바뀌지 않는다 —
/// 바뀐 자료를 반영하려면 프로세스를 다시 띄운다. 그것이 <see cref="MapDataVersion"/> 이 존재하는 이유다.
/// </summary>
public static class MapCatalog
{
    /// <summary>맵 파일이 있는 디렉터리를 직접 지정한다. 배포 배치가 저장소 구조와 다를 때 쓴다.</summary>
    public const string DirectoryVariable = "MMORPG_MAP_DIR";

    private static readonly Lazy<MapSet> Loaded = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// 맵 자료가 바뀌면 함께 바뀐다. 버전이 다른 프로세스끼리는 서로 입장을 거절한다.
    /// 예전에는 사람이 올리는 상수였고, 그래서 자료를 고치고 상수를 잊는 일이 생겼다.
    /// 지금은 파일 내용에서 계산하므로 한 칸만 고쳐도 반드시 달라진다.
    /// </summary>
    public static int MapDataVersion => Loaded.Value.Version;

    public static bool TryGet(int mapId, out MapDefinition map) => Loaded.Value.Maps.TryGetValue(mapId, out map!);

    public static IReadOnlyCollection<int> MapIds => [.. Loaded.Value.Maps.Keys];

    /// <summary>인스턴스 맵인가. 모르는 맵은 아니라고 답한다 — 라우팅이 그 위에서 결정을 내리기 때문이다.</summary>
    public static bool IsInstanced(int mapId) => TryGet(mapId, out var map) && map.Instanced;

    public static bool IsWalkable(int mapId, float x, float y)
    {
        if (!TryGet(mapId, out var map) || !float.IsFinite(x) || !float.IsFinite(y))
        {
            return false;
        }

        return map.IsTileWalkable((int)MathF.Floor(x / map.TileSize), (int)MathF.Floor(y / map.TileSize));
    }

    public static bool TryGetPortal(int mapId, float x, float y, out PortalDefinition portal)
    {
        portal = default!;
        if (!TryGet(mapId, out var map))
        {
            return false;
        }

        portal = map.Portals.FirstOrDefault(item =>
            x >= item.X && x < item.X + item.Width && y >= item.Y && y < item.Y + item.Height)!;
        return portal is not null;
    }

    private sealed record MapSet(IReadOnlyDictionary<int, MapDefinition> Maps, int Version);

    private static MapSet Load()
    {
        var directory = ResolveDirectory();
        var maps = new Dictionary<int, MapDefinition>();
        // 파일 이름 순으로 읽는다. 버전 계산이 디렉터리 열거 순서에 흔들리지 않아야 하기 때문이다.
        var files = Directory.GetFiles(directory, "*.json")
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            throw new InvalidOperationException($"맵 자료가 하나도 없다: {directory}");
        }

        var version = 2166136261u;
        foreach (var path in files)
        {
            var file = MapDataFile.Read(path);
            var map = file.ToDefinition();
            if (!maps.TryAdd(map.MapId, map))
            {
                throw new InvalidOperationException($"맵 번호가 겹친다: {map.MapId} ({path})");
            }

            foreach (var character in File.ReadAllText(path).Where(character => !char.IsWhiteSpace(character)))
            {
                version = (version ^ character) * 16777619u;
            }
        }

        VerifyRoutes(maps);

        // 최상위 비트를 떨어뜨려 항상 양수로 만든다. 이 값이 패킷에 int로 실린다.
        return new MapSet(maps, (int)(version & 0x7FFFFFFF));
    }

    /// <summary>
    /// 맵끼리 이어지는 자료를 읽는 순간 확인한다. 어긋난 자료로 기동하면 첫 입장이나 첫 포털에서 엉뚱하게 터지기 때문이다.
    /// 기본 Spawn과 포털 출발·도착 위치는 걸을 수 있는 칸이어야 하고, 도착 위치가 다시 포털이면 끝없이 전이한다.
    /// 포털 출발 위치는 포털 사각형의 중심이다(DataPipeline 검증과 같다).
    /// </summary>
    private static void VerifyRoutes(IReadOnlyDictionary<int, MapDefinition> maps)
    {
        foreach (var map in maps.Values)
        {
            if (!IsTileWalkable(map, map.SpawnX, map.SpawnY))
            {
                throw new InvalidOperationException(
                    $"맵 {map.MapId}: 기본 Spawn ({map.SpawnX}, {map.SpawnY})이 걸을 수 없는 칸이다.");
            }

            foreach (var portal in map.Portals)
            {
                VerifyPortal(maps, map, portal);
            }
        }
    }

    private static void VerifyPortal(IReadOnlyDictionary<int, MapDefinition> maps, MapDefinition map, PortalDefinition portal)
    {
        var where = $"맵 {map.MapId}의 포털 ({portal.X}, {portal.Y})";
        if (!IsTileWalkable(map, portal.X + portal.Width / 2, portal.Y + portal.Height / 2))
        {
            throw new InvalidOperationException($"{where}: 출발 위치가 걸을 수 없는 칸이다.");
        }

        if (!maps.TryGetValue(portal.TargetMapId, out var target))
        {
            throw new InvalidOperationException($"{where}: 없는 맵 {portal.TargetMapId}로 이어진다.");
        }

        if (!IsTileWalkable(target, portal.TargetX, portal.TargetY))
        {
            throw new InvalidOperationException(
                $"{where}: 도착 위치 ({portal.TargetX}, {portal.TargetY})가 맵 {target.MapId}에서 걸을 수 없는 칸이다.");
        }

        if (target.Portals.Any(other => portal.TargetX >= other.X && portal.TargetX < other.X + other.Width
                && portal.TargetY >= other.Y && portal.TargetY < other.Y + other.Height))
        {
            throw new InvalidOperationException($"{where}: 도착 위치가 다시 포털 안이라 끝없이 전이한다.");
        }
    }

    private static bool IsTileWalkable(MapDefinition map, float x, float y)
        => float.IsFinite(x)
        && float.IsFinite(y)
        && map.IsTileWalkable((int)MathF.Floor(x / map.TileSize), (int)MathF.Floor(y / map.TileSize));

    /// <summary>
    /// 맵 디렉터리를 찾는다. 실행 파일 옆에서 위로 올라가며 <c>data/maps</c> 를 찾고,
    /// 못 찾으면 현재 디렉터리에서 다시 올라간다. 개발 실행과 배포 배치를 모두 같은 규칙으로 덮는다.
    /// </summary>
    private static string ResolveDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Directory.Exists(configured))
            {
                throw new InvalidOperationException($"{DirectoryVariable} 가 가리키는 디렉터리가 없다: {configured}");
            }

            return configured;
        }

        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "data", "maps");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            $"맵 자료(data/maps)를 찾을 수 없다. {DirectoryVariable} 환경 변수로 경로를 지정할 수 있다.");
    }
}
