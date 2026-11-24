using System.Buffers.Binary;
using System.Text.Json;
using System.Xml.Linq;
using MemoryPack;
using SharedProtocol;
using SharedWorld;
using Xunit;

namespace UnitTests;

public sealed class EquipmentAbundanceTests
{
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MMORPG.slnx")))
            {
                directory = directory.Parent;
            }

            return directory!.FullName;
        }
    }

    private static string[][] Items => ReadCsv("data/master/item.csv");
    private static readonly string[] Types = ["Hat", "Top", "Bottom", "Shield", "Weapon", "Accessory", "Gem"];

    [Fact]
    public void EveryItemIconHasMasterData()
    {
        var masterCodes = Items.Select(row => int.Parse(row[0])).ToHashSet();
        var iconCodes = Directory.GetFiles(Path.Combine(Root, "TestClient/Assets/svg"), "icon_item_*.svg")
            .Select(Path.GetFileNameWithoutExtension)
            .Select(name => int.Parse(name!["icon_item_".Length..]))
            .Order()
            .ToArray();

        Assert.NotEmpty(iconCodes);
        Assert.DoesNotContain(iconCodes, code => !masterCodes.Contains(code));
    }

    [Theory]
    [InlineData("Hat", 24)]
    [InlineData("Top", 24)]
    [InlineData("Bottom", 24)]
    [InlineData("Shield", 24)]
    [InlineData("Weapon", 36)]
    [InlineData("Accessory", 24)]
    [InlineData("Gem", 24)]
    public void EveryVariantHasMasterAndAllDirectionalResources(string type, int count)
    {
        var items = Items.Where(row => row[1] == type).OrderBy(row => int.Parse(row[8])).ToArray();

        Assert.Equal(Enumerable.Range(1, count), items.Select(row => int.Parse(row[8])));
        foreach (var row in items)
        {
            CheckVariantResources(type, row);
        }
    }

    private static void CheckVariantResources(string type, string[] row)
    {
        int variant = int.Parse(row[8]);
        string prefix = type.ToLowerInvariant();

        if (type is "Accessory" or "Gem")
        {
            CheckAsset($"icon_{prefix}_{variant}", 64, 64);
        }
        else
        {
            CheckAsset($"{prefix}_{variant}", 200, 320);
            CheckAsset($"{prefix}_{variant}_back", 200, 320);
            CheckAsset($"side_{prefix}_{variant}", 200, 320);
            if (type == "Weapon")
            {
                CheckAsset($"weapon_{variant}_attack", 200, 320);
            }
        }

        if (variant >= (type == "Weapon" ? 12 : 9))
        {
            CheckAsset($"icon_item_{row[0]}", 64, 64);
        }
    }

    private static string[][] ReadCsv(string relativePath)
        => File.ReadLines(Path.Combine(Root, relativePath)).Skip(1).Select(line => line.Split(',')).ToArray();

    private static void CheckAsset(string key, int width, int height)
    {
        var svg = XDocument.Load(Path.Combine(Root, "TestClient/Assets/svg", key + ".svg")).Root!;
        Assert.Equal(width.ToString(), svg.Attribute("width")!.Value);
        Assert.Equal(height.ToString(), svg.Attribute("height")!.Value);

        var bytes = File.ReadAllBytes(Path.Combine(Root, "TestClient/Textures", key + ".png"));
        Assert.Equal(width, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)));
        Assert.Equal(height, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)));
    }

    [Fact]
    public void NewEquipmentHasExplicitAndValidAcquisitionPaths()
    {
        var items = Items;
        Assert.Equal(194, items.Length);
        Assert.Equal(194, items.Select(row => row[0]).Distinct().Count());
        Assert.Equal(180, items.Count(row => Types.Contains(row[1])));

        var added = items.Where(row => Types.Contains(row[1]) && int.Parse(row[8]) >= (row[1] == "Weapon" ? 12 : 9)).ToArray();
        Assert.Equal(121, added.Length);
        Assert.Equal(28, added.Count(row => row[11] == "1"));

        var stock = TownService.Find(102)!.Stock;
        Assert.Equal(49, stock.Length);

        var drops = ReadCsv("data/master/npc_drop.csv");
        foreach (var row in added)
        {
            int code = int.Parse(row[0]);
            Assert.InRange(int.Parse(row[5]), 2, 9);

            if (row[11] == "1")
            {
                Assert.Contains(code, stock);
                Assert.True(int.Parse(row[12]) > 0);
            }
            else
            {
                Assert.DoesNotContain(code, stock);
                Assert.Equal("0", row[12]);
                var drop = Assert.Single(drops, drop => drop[1] == row[0]);
                Assert.InRange(int.Parse(drop[2]), 1, 100);
            }
        }
    }

    [Fact]
    public void ExpandedShopCatalogStillFitsSinglePublicFrame()
    {
        var stock = TownService.Find(102)!.Stock;
        var entries = Items.Where(row => row[11] == "1" && int.Parse(row[12]) > 0).Select(row => new ShopEntry
        {
            Code = int.Parse(row[0]), Type = row[1], Name = row[2], LimitLevel = int.Parse(row[5]),
            Attack = int.Parse(row[6]), Defence = int.Parse(row[7]), ResourceVariant = int.Parse(row[8]),
            Rarity = int.Parse(row[9]), Price = int.Parse(row[12]), CanBuy = stock.Contains(int.Parse(row[0])),
        }).ToArray();

        var packet = MemoryPackSerializer.Serialize(new ShopCommandResponse
        {
            CommandId = new string('a', 32), Command = (byte)ShopCommand.List, ServiceId = 102, Entries = entries,
        });

        Assert.InRange(packet.Length, 1, PacketHeader.MaxFrameSize);
        Assert.Equal(49, entries.Count(entry => entry.CanBuy));
    }

    [Fact]
    public void WardrobeSourceAndGeneratedManifestAgree()
    {
        using var source = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "TestClient/Assets/wardrobe-design.json")));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "TestClient/Assets/wardrobe-manifest.json")));
        var themes = source.RootElement.GetProperty("Themes").EnumerateArray().ToArray();

        Assert.Equal(16, themes.Length);
        Assert.Equal(16, themes.Select(t => t.GetProperty("Style").GetInt32()).Distinct().Count());
        foreach (var theme in themes)
        {
            var item = Items.Single(row => row[0] == (2100 + theme.GetProperty("Variant").GetInt32()).ToString());
            Assert.Equal(theme.GetProperty("Level").GetInt32(), int.Parse(item[5]));
            Assert.Equal(theme.GetProperty("Shop").GetBoolean(), item[11] == "1");
        }

        Assert.Equal(445, manifest.RootElement.GetProperty("assetCount").GetInt32());
        Assert.Equal(445, manifest.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetString()).Distinct().Count());
    }

    [Fact]
    public void ClientsWithoutExpandedTexturesMustUpdate()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "LoginServer/appsettings.json")));
        var minimum = settings.RootElement.GetProperty("ClientAccess").GetProperty("MinimumClientVersion").GetString()!;
        Assert.Equal(ClientBuild.Version, minimum);

        var options = new LoginServer.Application.ClientAccessOptions { MinimumClientVersion = minimum };
        Assert.False(options.AcceptsClientVersion("1.3.0"));
        Assert.True(options.AcceptsClientVersion(ClientBuild.Version));
    }
}
