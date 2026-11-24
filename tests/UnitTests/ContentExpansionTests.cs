using System.Globalization;
using MemoryPack;
using SharedProtocol;
using SharedWorld;
using Xunit;

namespace UnitTests;

public class ContentExpansionTests
{
    private static string DataPath(string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "data", "master")))
        {
            root = root.Parent;
        }

        return Path.Combine(root!.FullName, "data", path);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void 출발점에서_NPC와_포털과_신규_스폰까지_이동할_수_있다(int mapId)
    {
        Assert.True(MapCatalog.TryGet(mapId, out var map));
        var reachable = ReachableTiles(map);
        void Check(float x, float y) => Assert.Contains(((int)(x / map.TileSize), (int)(y / map.TileSize)), reachable);

        foreach (var npc in map.Services)
        {
            Check(npc.X, npc.Y);
        }

        foreach (var portal in map.Portals)
        {
            Check(portal.X + portal.Width / 2, portal.Y + portal.Height / 2);
            Assert.True(MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY));
        }

        foreach (var row in File.ReadLines(DataPath("game/npc_spawn.csv")).Skip(1).Select(line => line.Split(',')))
        {
            if (int.Parse(row[2]) != mapId || int.Parse(row[3]) < 4)
            {
                continue;
            }

            Check(float.Parse(row[4], CultureInfo.InvariantCulture), float.Parse(row[5], CultureInfo.InvariantCulture));
            Check(float.Parse(row[6], CultureInfo.InvariantCulture), float.Parse(row[7], CultureInfo.InvariantCulture));
        }
    }

    // 출발점에서 상하좌우로 번져 나가며 걸을 수 있는 타일을 모두 모은다.
    private static HashSet<(int X, int Y)> ReachableTiles(MapDefinition map)
    {
        var reachable = new HashSet<(int X, int Y)>();
        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue(((int)(map.SpawnX / map.TileSize), (int)(map.SpawnY / map.TileSize)));

        while (queue.TryDequeue(out var tile))
        {
            if (!map.IsTileWalkable(tile.X, tile.Y) || !reachable.Add(tile))
            {
                continue;
            }

            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                queue.Enqueue((tile.X + dx, tile.Y + dy));
            }
        }

        return reachable;
    }

    [Fact]
    public void 서비스_거리는_경계와_비정상_좌표를_검증한다()
    {
        var service = new TownService { X = 100, Y = 200, Radius = 192 };

        Assert.True(service.InRange(292, 200));
        Assert.False(service.InRange(293, 200));
        Assert.False(service.InRange(float.NaN, 200));
        Assert.False(service.InRange(100, float.PositiveInfinity));

        Assert.Null(TownService.Find(0));
        Assert.True(TownService.Find(103)!.GivesQuests);
    }

    [Fact]
    public void 추가_장비는_획득_경로가_있고_귀속_보스_무기는_상점에서_팔지_않는다()
    {
        var items = File.ReadLines(DataPath("master/item.csv")).Skip(1).Select(line => line.Split(',')).ToArray();
        var drops = File.ReadLines(DataPath("master/npc_drop.csv")).Skip(1).Select(line => int.Parse(line.Split(',')[1])).ToHashSet();
        var quests = File.ReadLines(DataPath("master/quest.csv")).Skip(1).Select(line => int.Parse(line.Split(',')[8])).ToHashSet();
        var stock = new[] { 101, 102 }.SelectMany(id => TownService.Find(id)!.Stock).ToHashSet();
        var addedEquipment = items.Where(row =>
            row[1] is "Hat" or "Top" or "Bottom" or "Shield" or "Weapon" or "Accessory" or "Gem" && int.Parse(row[8]) >= 4);

        foreach (var item in addedEquipment)
        {
            int code = int.Parse(item[0]);
            Assert.True(stock.Contains(code) || drops.Contains(code) || quests.Contains(code), $"획득 경로 없음: {code}");
            if (stock.Contains(code))
            {
                Assert.Equal("1", item[11]);
                Assert.True(int.Parse(item[12]) > 0);
            }
        }

        foreach (int code in new[] { 2509, 2510, 2511 })
        {
            Assert.DoesNotContain(code, stock);
            Assert.Equal("0", items.Single(row => row[0] == code.ToString())[11]);
        }
    }

    [Fact]
    public void 상점_목록과_서비스_ID가_프로토콜에서_유지된다()
    {
        var request = MemoryPackSerializer.Deserialize<ShopCommandRequest>(MemoryPackSerializer.Serialize(
            new ShopCommandRequest { Command = (byte)ShopCommand.List, ServiceId = 102, Quantity = 1 }))!;
        Assert.Equal(102, request.ServiceId);

        var response = MemoryPackSerializer.Deserialize<ShopCommandResponse>(MemoryPackSerializer.Serialize(
            new ShopCommandResponse { Command = (byte)ShopCommand.List, ServiceId = 102, Entries =
                [new ShopEntry { Code = 2104, Name = "강철 모자", Price = 180, CanBuy = true }] }))!;
        Assert.Equal(180, Assert.Single(response.Entries).Price);

        var quest = MemoryPackSerializer.Deserialize<QuestCommandRequest>(MemoryPackSerializer.Serialize(
            new QuestCommandRequest { ServiceId = 103, QuestId = 6 }))!;
        Assert.Equal(103, quest.ServiceId);

        var questList = MemoryPackSerializer.Deserialize<QuestListResponse>(MemoryPackSerializer.Serialize(
            new QuestListResponse
            {
                Quests = [new QuestEntry { RewardItemName = "대지 파괴자 무기", RewardItemType = "Weapon", RewardItemImage = 9 }],
            }))!;
        Assert.Equal(9, Assert.Single(questList.Quests).RewardItemImage);
        Assert.Equal("대지 파괴자 무기", questList.Quests[0].RewardItemName);
    }
}
