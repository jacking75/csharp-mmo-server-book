using DataPipeline;
using DBWorkerServer;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;

// 확장 콘텐츠: 실제 CSV 자료를 들여와 상점·보스 퀘스트·외형 장비가 DB 저장 경로에서 지켜지는지 본다.
internal static partial class DatabaseContractVerification
{
    /// <summary>확장 검사 캐릭터와 그 writer lease. 상점·퀘스트 명령은 모두 이 주인 이름으로 만든다.</summary>
    /// <summary>확장 검사 캐릭터와 그 writer lease. 구매는 Field처럼 미리 받아 둔 아이템 번호(<paramref name="ItemIds"/>)를 붙인다.</summary>
    private sealed record ExpansionOwner(long CharacterId, long Epoch, Queue<long> ItemIds)
    {
        public const string OwnerId = "expansion-contract";

        /// <summary>구매가 새로 만드는 칸은 이 검사의 구매에서 모두 한 칸이다(장비 1개, 재료는 한 스택).</summary>
        public ShopCommandRequestData Shop(ShopCommand command, int code = 0, int quantity = 1, long itemId = 0,
            int serviceId = 102) => new()
        {
            WorldId = 1, CharacterId = CharacterId, OwnerId = OwnerId, OwnerEpoch = Epoch,
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)command, ItemCode = code,
            Quantity = quantity, CharacterItemId = itemId, ServiceId = serviceId,
            NewItemIds = command == ShopCommand.Buy ? [ItemIds.Dequeue()] : [],
        };

        public QuestCommandRequestData Quest(int id, QuestCommand command) => new()
        {
            WorldId = 1, CharacterId = CharacterId, OwnerId = OwnerId, OwnerEpoch = Epoch,
            QuestId = id, Command = (byte)command, CommandId = Guid.NewGuid().ToString("N"),
        };
    }

    private static async Task VerifyExpansionContractsAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory allConnections, long accountId)
    {
        var data = await ImportRealGameDataAsync(allConnections, dialect);
        var connections = new RelationalConnectionFactory(Options.Create(CreateWorldOptions(source, "Game1")));
        var options = new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 120, InventoryCapacity = 64 };
        var characters = new CharacterRepository(connections, dialect, options);
        // 실제 자료의 스킬은 모두 레벨 1이다. 격리 DB에서만 한 스킬을 레벨 9로 제한해 보상 시 습득 경로를 검사한다.
        await using (var master = await connections.OpenAsync("Master"))
        {
            await ExecuteAsync(master,
                $"UPDATE {dialect.QuoteIdentifier("Skill")} SET {dialect.QuoteIdentifier("RequiredLevel")}=9"
                + $" WHERE {dialect.QuoteIdentifier("SkillId")}=1003");
        }

        var characterId = await CreateCharacterAsync(characters, 1, accountId, "ExpCheck");
        Require(characterId > 0, "Expansion character creation failed.");
        var initial = await LoadInventoryAsync(characters, characterId);
        Require(initial.Items.Length == 21 && initial.Items.All(item => item.ResourceVariant <= 3),
            "Expansion equipment leaked into starter inventory.");

        var q = dialect.QuoteIdentifier;
        await using var game = await connections.OpenAsync("Game");
        await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Level")}=9,{q("Gold")}=10000 WHERE {q("CharacterId")}=@id",
            ("@id", characterId));
        var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = ExpansionOwner.OwnerId, RequestId = Guid.NewGuid().ToString("N"),
        }, default);
        Require(acquired.Result == 0, "Expansion owner acquisition failed.");
        var owner = new ExpansionOwner(characterId, acquired.Data!.OwnerEpoch,
            new Queue<long>(await ReserveItemIdsAsync(connections, dialect, options, 32)));

        var economy = new EconomyRepository(connections, dialect, options);
        await VerifyExpansionShopAsync(economy, characters, owner);

        var quests = new QuestRepository(connections, dialect, options);
        await VerifyQuestAcceptReplayAsync(quests, owner);
        var combat = new CombatRepository(connections, dialect, options, quests);
        await VerifyBossKillProgressAsync(data, combat, quests, owner);
        await VerifyBossQuestCompletionAsync(connections, dialect, characters, quests, owner);
        await VerifyBoundRewardNotSellableAsync(characters, economy, owner);
        await VerifyWardrobeAsync(characters, economy, combat, owner);

        await ExecuteAsync(game, $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id",
            ("@id", characterId));
        Require((await quests.AcceptAsync(owner.Quest(7, QuestCommand.Accept), default)).Result != 0, "Expired owner accepted quest.");
        Require((await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 2104), default)).Result != 0, "Expired owner bought equipment.");
        Console.WriteLine("Expansion: real CSV import, starter isolation, prices/stock, shop replay,"
            + " boss quest replay/full bag/binding/lease checks passed.");
    }

    /// <summary>저장소의 data 폴더에서 실제 기획 자료를 읽어 검증하고 Master·월드 1 DB에 들여온다.</summary>
    private static async Task<GameDataSet> ImportRealGameDataAsync(IRelationalConnectionFactory allConnections, IDatabaseDialect dialect)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "data", "master")))
        {
            root = root.Parent;
        }

        Require(root is not null, "Expansion data directory was not found.");

        var report = new ValidationReport();
        var data = GameDataSet.Load(Path.Combine(root!.FullName, "data"), report);
        data.Validate(report);
        Require(!report.HasErrors, string.Join(Environment.NewLine, report.Errors));

        var importer = new GameDataImporter(allConnections, dialect);
        await importer.ImportMasterAsync(data);
        await importer.ImportWorldAsync(data, "Game1", 1);
        return data;
    }

    /// <summary>Field가 하듯 아이템 번호 구간을 받아 둔다. 구매·드롭은 이 번호로 새 칸을 만든다.</summary>
    private static async Task<List<long>> ReserveItemIdsAsync(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
        DbWorkerOptions options, int count)
    {
        var block = await new ItemRepository(connections, dialect, options).ReserveAsync(
            new ItemIdReserveRequest { WorldId = options.WorldId, Count = count }, default);
        Require(block.Result == 0 && block.Data is not null && SharedWorld.ItemIds.WorldOf(block.Data.First) == options.WorldId,
            "Item id reservation failed.");
        return [.. Enumerable.Range(0, count).Select(offset => block.Data!.First + offset)];
    }

    private static async Task<EquipmentStateData> LoadInventoryAsync(CharacterRepository characters, long characterId)
        => (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;

    private static async Task VerifyExpansionShopAsync(EconomyRepository economy, CharacterRepository characters, ExpansionOwner owner)
    {
        var listed = await economy.ShopAsync(owner.Shop(ShopCommand.List), default);
        Require(listed.Result == 0 && listed.Data!.Entries.Count(item => item.CanBuy) == SharedWorld.TownService.Find(102)!.Stock.Length
            && listed.Data.Entries.Single(item => item.Code == 2104).Price == 180
            && !listed.Data.Entries.Single(item => item.Code == 2507).CanBuy
            && listed.Data.Entries.All(item => item.Code != 2509), "Shop catalog price/stock/bound contract failed.");

        var purchase = owner.Shop(ShopCommand.Buy, 2104);
        var bought = await economy.ShopAsync(purchase, default);
        var replay = await economy.ShopAsync(purchase, default);
        Require(bought.Result == 0 && replay.Result == 0 && replay.Data!.Gold == 9820, "Shop purchase receipt replay failed.");
        purchase.ItemCode = 2204;
        Require((await economy.ShopAsync(purchase, default)).Result == (int)EconomyResult.RequestConflict,
            "Shop command conflict was accepted.");

        Require((await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 2507), default)).Result == (int)EconomyResult.NotTradable,
            "Drop-only item was purchasable.");
        var blacksmithStock = await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 2104, serviceId: 101), default);
        Require(blacksmithStock.Result == (int)EconomyResult.NotTradable, "Merchant sold blacksmith stock.");
        var zeroQuantity = await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 2104, quantity: 0), default);
        Require(zeroQuantity.Result == (int)EconomyResult.InvalidRequest, "Zero quantity was accepted.");
        Require((await economy.ShopAsync(owner.Shop(ShopCommand.List, serviceId: 0), default)).Result == (int)EconomyResult.InvalidRequest,
            "Unknown service was accepted.");

        var material = await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 3001, quantity: 4, serviceId: 101), default);
        Require(material.Result == 0, "Material purchase failed.");
        var inventory = await LoadInventoryAsync(characters, owner.CharacterId);
        Require(inventory.Items.Count(item => item.Code == 2104) == 1, "Shop replay duplicated equipment.");

        var stack = inventory.Items.Single(item => item.Code == 3001);
        var sell = owner.Shop(ShopCommand.Sell, itemId: stack.CharacterItemId, serviceId: 101);
        var sold = await economy.ShopAsync(sell, default);
        Require(sold.Result == 0 && sold.Data!.Gold == 9700 && sold.Data.Quantity == 4, "Whole-stack sell or 50% price failed.");
        Require((await economy.ShopAsync(sell, default)).Data!.Gold == sold.Data!.Gold, "Sell replay minted gold.");

        var equipped = inventory.Equipped.First(item => item.CharacterItemId > 0);
        var equippedSale = await economy.ShopAsync(owner.Shop(ShopCommand.Sell, itemId: equipped.CharacterItemId), default);
        Require(equippedSale.Result == (int)EconomyResult.Equipped, "Equipped item was sold.");
    }

    private static async Task VerifyQuestAcceptReplayAsync(QuestRepository quests, ExpansionOwner owner)
    {
        var accept = owner.Quest(6, QuestCommand.Accept);
        var accepted = await quests.AcceptAsync(accept, default);
        var acceptedAgain = await quests.AcceptAsync(accept, default);
        Require(accepted.Result == 0 && acceptedAgain.Result == 0, "Quest accept replay failed.");
        accept.QuestId = 7;
        Require((await quests.AcceptAsync(accept, default)).Result == (int)QuestResult.RequestConflict,
            "Quest accept payload conflict was accepted.");

        var stale = owner.Quest(7, QuestCommand.Accept);
        stale.OwnerEpoch++;
        Require((await quests.AcceptAsync(stale, default)).Result != 0, "Stale owner accepted a quest.");
    }

    private static async Task VerifyBossKillProgressAsync(GameDataSet data, CombatRepository combat, QuestRepository quests,
        ExpansionOwner owner)
    {
        var boss = data.NpcTypes.Single(npc => npc.NpcTypeId == 4);
        var kill = new CombatRewardRequest
        {
            WorldId = 1, CharacterId = owner.CharacterId, OwnerId = ExpansionOwner.OwnerId, OwnerEpoch = owner.Epoch,
            RequestId = Guid.NewGuid().ToString("N"), NpcTypeId = boss.NpcTypeId,
            Exp = boss.ExpReward, Gold = boss.GoldReward, ClassCode = 0,
        };
        Require((await combat.RewardAsync(kill, default)).Result == 0 && (await combat.RewardAsync(kill, default)).Result == 0,
            "Boss kill replay failed.");

        var list = await quests.ListAsync(new QuestListRequestData { WorldId = 1, CharacterId = owner.CharacterId }, default);
        Require(list.Data!.Progress.Single(quest => quest.QuestId == 6) is { Progress: 1, Status: 1 },
            "Boss quest progress was duplicated.");
    }

    private static async Task VerifyBossQuestCompletionAsync(RelationalConnectionFactory connections, IDatabaseDialect dialect,
        CharacterRepository characters, QuestRepository quests, ExpansionOwner owner)
    {
        var complete = owner.Quest(6, QuestCommand.Complete);
        var inventory = await LoadInventoryAsync(characters, owner.CharacterId);
        var fullBag = new QuestRepository(connections, dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 120, InventoryCapacity = inventory.Items.Length });
        var beforeGold = inventory.Gold;
        Require((await fullBag.CompleteAsync(complete, default)).Result == (int)QuestResult.InventoryFull,
            "Full bag lost protected boss reward.");
        var list = await quests.ListAsync(new QuestListRequestData { WorldId = 1, CharacterId = owner.CharacterId }, default);
        Require(list.Data!.Progress.Single(quest => quest.QuestId == 6).Status == 1, "Full bag consumed quest completion.");

        var completed = await quests.CompleteAsync(complete, default);
        var completedAgain = await quests.CompleteAsync(complete, default);
        Require(completed.Result == 0 && completedAgain.Result == 0 && completed.Data!.Gold == beforeGold + 300,
            "Boss guaranteed reward replay failed.");
        Require(completed.Data!.LearnedSkillIds.Count > 0, "Quest reward did not synchronize newly eligible skills.");
        Require(list.Data.Quests.Single(quest => quest.QuestId == 6).RewardItemName.Length > 0,
            "Boss reward presentation metadata was missing.");
        Require((await quests.CompleteAsync(owner.Quest(6, QuestCommand.Complete), default)).Result == (int)QuestResult.NotCompletable,
            "One-time boss quest paid twice.");
    }

    private static async Task VerifyBoundRewardNotSellableAsync(CharacterRepository characters, EconomyRepository economy,
        ExpansionOwner owner)
    {
        var inventory = await LoadInventoryAsync(characters, owner.CharacterId);
        var bound = inventory.Items.Single(item => item.Code == 2509);
        var boundSale = await economy.ShopAsync(owner.Shop(ShopCommand.Sell, itemId: bound.CharacterItemId), default);
        Require(boundSale.Result == (int)EconomyResult.NotTradable, "Bound boss reward was sold.");
    }

    // 확장 상점 장비와 최댓값 외형도 실제 마스터·DB 저장 경로를 지난다.
    private static async Task VerifyWardrobeAsync(CharacterRepository characters, EconomyRepository economy, CombatRepository combat,
        ExpansionOwner owner)
    {
        var wardrobeBuy = owner.Shop(ShopCommand.Buy, 2515);
        Require((await economy.ShopAsync(wardrobeBuy, default)).Result == 0, "Wardrobe shop weapon could not be bought.");
        Require((await economy.ShopAsync(owner.Shop(ShopCommand.Buy, 2536), default)).Result == (int)EconomyResult.NotTradable,
            "Bound wardrobe drop was purchasable.");

        var wardrobeDrop = new CombatRewardRequest
        {
            WorldId = 1, CharacterId = owner.CharacterId, OwnerId = ExpansionOwner.OwnerId, OwnerEpoch = owner.Epoch,
            RequestId = Guid.NewGuid().ToString("N"), NpcTypeId = 7, ClassCode = 0,
            Items =
            [
                new ItemGrantData { ItemCode = 2536, NewItemId = owner.ItemIds.Dequeue() },
                new ItemGrantData { ItemCode = 2124, NewItemId = owner.ItemIds.Dequeue() },
            ],
        };
        Require((await combat.RewardAsync(wardrobeDrop, default)).Result == 0
            && (await combat.RewardAsync(wardrobeDrop, default)).Result == 0, "Wardrobe drop replay failed.");

        var inventory = await LoadInventoryAsync(characters, owner.CharacterId);
        var finalWeapon = inventory.Items.Single(item => item.Code == 2536);
        var wardrobeEquip = new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = owner.CharacterId, OwnerId = ExpansionOwner.OwnerId, OwnerEpoch = owner.Epoch,
            CommandId = Guid.NewGuid().ToString("N"), Slot = (byte)EquipmentSlotCode.Weapon,
            CharacterItemId = finalWeapon.CharacterItemId,
            ExpectedVersion = inventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon).Version,
        };
        Require((await characters.ChangeEquipmentAsync(wardrobeEquip, default)).Data?.Appearance.Weapon == 36,
            "Weapon variant 36 could not be equipped.");

        inventory = await LoadInventoryAsync(characters, owner.CharacterId);
        Require(inventory.Appearance.Weapon == 36 && inventory.Items.Count(item => item.Code == 2536) == 1
            && inventory.Items.Single(item => item.Code == 2124).ResourceVariant == 24, "Wardrobe persistence or replay duplicated items.");
    }
}
