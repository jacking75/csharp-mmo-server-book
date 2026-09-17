using DataPipeline;
using DBWorkerServer;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;

internal static partial class DatabaseContractVerification
{
    private static async Task VerifyExpansionContractsAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory allConnections, long accountId)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "data", "master"))) root = root.Parent;
        Require(root is not null, "Expansion data directory was not found.");
        var report = new ValidationReport();
        var data = GameDataSet.Load(Path.Combine(root!.FullName, "data"), report);
        data.Validate(report);
        Require(!report.HasErrors, string.Join(Environment.NewLine, report.Errors));
        var importer = new GameDataImporter(allConnections, dialect);
        await importer.ImportMasterAsync(data);
        await importer.ImportWorldAsync(data, "Game1", 1);
        var connections = new RelationalConnectionFactory(Options.Create(CreateWorldOptions(source, "Game1")));
        var options = new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 120, InventoryCapacity = 64 };
        var characters = new CharacterRepository(connections, dialect, options);
        // 실제 자료의 스킬은 모두 레벨 1이다. 격리 DB에서만 한 스킬을 레벨 9로 제한해 보상 시 습득 경로를 검사한다.
        await using (var master = await connections.OpenAsync("Master"))
            await ExecuteAsync(master, $"UPDATE {dialect.QuoteIdentifier("Skill")} SET {dialect.QuoteIdentifier("RequiredLevel")}=9 WHERE {dialect.QuoteIdentifier("SkillId")}=1003");
        var characterId = await CreateCharacterAsync(characters, 1, accountId, "ExpCheck");
        Require(characterId > 0, "Expansion character creation failed.");
        var initial = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        Require(initial.Items.Length == 21 && initial.Items.All(item => item.ResourceVariant <= 3), "Expansion equipment leaked into starter inventory.");
        var q = dialect.QuoteIdentifier;
        await using var game = await connections.OpenAsync("Game");
        await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Level")}=9,{q("Gold")}=10000 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var owner = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", RequestId = Guid.NewGuid().ToString("N"),
        }, default);
        Require(owner.Result == 0, "Expansion owner acquisition failed.");
        var epoch = owner.Data!.OwnerEpoch;
        var economy = new EconomyRepository(connections, dialect, options);
        ShopCommandRequestData Shop(ShopCommand command, int code = 0, int quantity = 1, long itemId = 0, int serviceId = 102) => new()
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)command, ItemCode = code,
            Quantity = quantity, CharacterItemId = itemId, ServiceId = serviceId,
        };
        var listed = await economy.ShopAsync(Shop(ShopCommand.List), default);
        Require(listed.Result == 0 && listed.Data!.Entries.Count(item => item.CanBuy) == SharedWorld.TownService.Find(102)!.Stock.Length
            && listed.Data.Entries.Single(item => item.Code == 2104).Price == 180
            && !listed.Data.Entries.Single(item => item.Code == 2507).CanBuy
            && listed.Data.Entries.All(item => item.Code != 2509), "Shop catalog price/stock/bound contract failed.");
        var purchase = Shop(ShopCommand.Buy, 2104);
        var bought = await economy.ShopAsync(purchase, default);
        var replay = await economy.ShopAsync(purchase, default);
        Require(bought.Result == 0 && replay.Result == 0 && replay.Data!.Gold == 9820, "Shop purchase receipt replay failed.");
        purchase.ItemCode = 2204;
        Require((await economy.ShopAsync(purchase, default)).Result == (int)EconomyResult.RequestConflict, "Shop command conflict was accepted.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2507), default)).Result == (int)EconomyResult.NotTradable, "Drop-only item was purchasable.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2104, serviceId: 101), default)).Result == (int)EconomyResult.NotTradable, "Merchant sold blacksmith stock.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2104, quantity: 0), default)).Result == (int)EconomyResult.InvalidRequest, "Zero quantity was accepted.");
        Require((await economy.ShopAsync(Shop(ShopCommand.List, serviceId: 0), default)).Result == (int)EconomyResult.InvalidRequest, "Unknown service was accepted.");
        var material = await economy.ShopAsync(Shop(ShopCommand.Buy, 3001, quantity: 4, serviceId: 101), default);
        Require(material.Result == 0, "Material purchase failed.");
        var inventory = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        Require(inventory.Items.Count(item => item.Code == 2104) == 1, "Shop replay duplicated equipment.");
        var stack = inventory.Items.Single(item => item.Code == 3001);
        var sell = Shop(ShopCommand.Sell, itemId: stack.CharacterItemId, serviceId: 101);
        var sold = await economy.ShopAsync(sell, default);
        Require(sold.Result == 0 && sold.Data!.Gold == 9700 && sold.Data.Quantity == 4, "Whole-stack sell or 50% price failed.");
        Require((await economy.ShopAsync(sell, default)).Data!.Gold == sold.Data!.Gold, "Sell replay minted gold.");
        var equipped = inventory.Equipped.First(item => item.CharacterItemId > 0);
        Require((await economy.ShopAsync(Shop(ShopCommand.Sell, itemId: equipped.CharacterItemId), default)).Result == (int)EconomyResult.Equipped, "Equipped item was sold.");

        var quests = new QuestRepository(connections, dialect, options);
        QuestCommandRequestData Quest(int id, QuestCommand command) => new()
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            QuestId = id, Command = (byte)command, CommandId = Guid.NewGuid().ToString("N"),
        };
        var accept = Quest(6, QuestCommand.Accept);
        var accepted = await quests.AcceptAsync(accept, default);
        var acceptedAgain = await quests.AcceptAsync(accept, default);
        Require(accepted.Result == 0 && acceptedAgain.Result == 0, "Quest accept replay failed.");
        accept.QuestId = 7;
        Require((await quests.AcceptAsync(accept, default)).Result == (int)QuestResult.RequestConflict, "Quest accept payload conflict was accepted.");
        var stale = Quest(7, QuestCommand.Accept);
        stale.OwnerEpoch++;
        Require((await quests.AcceptAsync(stale, default)).Result != 0, "Stale owner accepted a quest.");
        var combat = new CombatRepository(connections, dialect, options, quests);
        var boss = data.NpcTypes.Single(npc => npc.NpcTypeId == 4);
        var kill = new CombatRewardRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            RequestId = Guid.NewGuid().ToString("N"), NpcTypeId = boss.NpcTypeId,
            Exp = boss.ExpReward, Gold = boss.GoldReward, ClassCode = 0,
        };
        Require((await combat.RewardAsync(kill, default)).Result == 0 && (await combat.RewardAsync(kill, default)).Result == 0,
            "Boss kill replay failed.");
        var list = await quests.ListAsync(new QuestListRequestData { WorldId = 1, CharacterId = characterId }, default);
        Require(list.Data!.Progress.Single(quest => quest.QuestId == 6) is { Progress: 1, Status: 1 }, "Boss quest progress was duplicated.");
        var complete = Quest(6, QuestCommand.Complete);
        inventory = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        var fullBag = new QuestRepository(connections, dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 120, InventoryCapacity = inventory.Items.Length });
        var beforeGold = inventory.Gold;
        Require((await fullBag.CompleteAsync(complete, default)).Result == (int)QuestResult.InventoryFull, "Full bag lost protected boss reward.");
        list = await quests.ListAsync(new QuestListRequestData { WorldId = 1, CharacterId = characterId }, default);
        Require(list.Data!.Progress.Single(quest => quest.QuestId == 6).Status == 1, "Full bag consumed quest completion.");
        var completed = await quests.CompleteAsync(complete, default);
        var completedAgain = await quests.CompleteAsync(complete, default);
        Require(completed.Result == 0 && completedAgain.Result == 0 && completed.Data!.Gold == beforeGold + 300, "Boss guaranteed reward replay failed.");
        Require(completed.Data!.LearnedSkillIds.Count > 0, "Quest reward did not synchronize newly eligible skills.");
        Require(list.Data.Quests.Single(quest => quest.QuestId == 6).RewardItemName.Length > 0,
            "Boss reward presentation metadata was missing.");
        Require((await quests.CompleteAsync(Quest(6, QuestCommand.Complete), default)).Result == (int)QuestResult.NotCompletable, "One-time boss quest paid twice.");
        inventory = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        var bound = inventory.Items.Single(item => item.Code == 2509);
        Require((await economy.ShopAsync(Shop(ShopCommand.Sell, itemId: bound.CharacterItemId), default)).Result == (int)EconomyResult.NotTradable, "Bound boss reward was sold.");
        // 확장 상점 장비와 최댓값 외형도 실제 마스터·DB 저장 경로를 지난다.
        var wardrobeBuy = Shop(ShopCommand.Buy, 2515);
        Require((await economy.ShopAsync(wardrobeBuy, default)).Result == 0, "Wardrobe shop weapon could not be bought.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2536), default)).Result == (int)EconomyResult.NotTradable,
            "Bound wardrobe drop was purchasable.");
        var wardrobeDrop = new CombatRewardRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            RequestId = Guid.NewGuid().ToString("N"), NpcTypeId = 7, ClassCode = 0, ItemCodes = [2536, 2124],
        };
        Require((await combat.RewardAsync(wardrobeDrop, default)).Result == 0
            && (await combat.RewardAsync(wardrobeDrop, default)).Result == 0, "Wardrobe drop replay failed.");
        inventory = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        var finalWeapon = inventory.Items.Single(item => item.Code == 2536);
        var wardrobeEquip = new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            CommandId = Guid.NewGuid().ToString("N"), Slot = (byte)EquipmentSlotCode.Weapon,
            CharacterItemId = finalWeapon.CharacterItemId,
            ExpectedVersion = inventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon).Version,
        };
        Require((await characters.ChangeEquipmentAsync(wardrobeEquip, default)).Data?.Appearance.Weapon == 36,
            "Weapon variant 36 could not be equipped.");
        inventory = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!;
        Require(inventory.Appearance.Weapon == 36 && inventory.Items.Count(item => item.Code == 2536) == 1
            && inventory.Items.Single(item => item.Code == 2124).ResourceVariant == 24, "Wardrobe persistence or replay duplicated items.");
        await ExecuteAsync(game, $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        Require((await quests.AcceptAsync(Quest(7, QuestCommand.Accept), default)).Result != 0, "Expired owner accepted quest.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2104), default)).Result != 0, "Expired owner bought equipment.");
        Console.WriteLine("Expansion: real CSV import, starter isolation, prices/stock, shop replay, boss quest replay/full bag/binding/lease checks passed.");
    }
}
