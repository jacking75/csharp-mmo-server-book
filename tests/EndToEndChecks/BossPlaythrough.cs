using Microsoft.Data.Sqlite;
using SharedProtocol;

// 준비 단계만 격리 SQLite에 쓴다. 입장 이후에는 이동·전투·거래·보상을 모두 공개 패킷으로 검증한다.
static class BossPlaythrough
{
    private static readonly int[] BossQuestIds = [6, 7];

    public static async Task PrepareAsync(string databasePath, long characterId, long accountId, string nickname)
    {
        var path = RequireIsolatedGameDatabase(databasePath);

        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString();
        await using var db = new SqliteConnection(connectionString);
        await db.OpenAsync();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE Character SET Level=7, Gold=5000, Hp=220
            WHERE CharacterId=@id AND AccountId=@account AND Nickname=@nickname
              AND Level=1 AND Exp=0 AND IsStatus=0 AND IsDelete=0
              AND EXISTS (SELECT 1 FROM CharacterRuntime r WHERE r.CharacterId=Character.CharacterId
                          AND r.OwnerEpoch=0 AND r.StateVersion=0 AND r.OwnerId IS NULL);
            """;
        command.Parameters.AddWithValue("@id", characterId);
        command.Parameters.AddWithValue("@account", accountId);
        command.Parameters.AddWithValue("@nickname", nickname);
        Require(await command.ExecuteNonQueryAsync() == 1, "Fixture must target only this run's never-entered character.");

        command.CommandText = "UPDATE CharacterRuntime SET Hp=220"
            + " WHERE CharacterId=@id AND OwnerEpoch=0 AND StateVersion=0 AND OwnerId IS NULL";
        Require(await command.ExecuteNonQueryAsync() == 1, "Fixture runtime changed concurrently.");
        transaction.Commit();
        Console.WriteLine("Boss fixture: newly created level 7 warrior, 5000 gold; live master stats and rules unchanged.");
    }

    /// <summary>준비 단계가 건드려도 되는 DB인지 확인한다. 이번 실행이 만든 격리 자료 폴더의 월드 1 DB만 허락한다.</summary>
    private static string RequireIsolatedGameDatabase(string databasePath)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MMORPG.slnx")))
        {
            root = root.Parent;
        }

        var path = Path.GetFullPath(databasePath);
        var relative = root is null ? "" : Path.GetRelativePath(Path.Combine(root.FullName, ".local-data"), path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length != 3 || !parts[0].StartsWith("content-online-", StringComparison.Ordinal)
            || parts[1] != "sqlite" || parts[2] != "game-world-1.db" || !File.Exists(path))
        {
            throw new InvalidOperationException("Boss fixture requires .local-data/content-online-*/sqlite/game-world-1.db.");
        }

        return path;
    }

    public static async Task RunAsync(Func<Task<GatewaySession>> enter)
    {
        CharacterProgress saved;
        long[] rewardIds;
        await using (var session = await enter())
        {
            Exception? failure = null;
            try
            {
                (saved, rewardIds) = await PlayJourneyAsync(session);
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                try
                {
                    await session.LeaveAsync();
                }
                catch (Exception error) when (failure is not null)
                {
                    Console.Error.WriteLine($"Cleanup after failed boss check: {error.Message}");
                }
            }
        }

        await VerifyPersistedAfterReentryAsync(enter, saved, rewardIds);
    }

    /// <summary>장비 구입부터 두 보스 처치, 퀘스트 완료까지 한 번 돈다. 마지막 진행 상태와 보상 아이템 번호를 돌려준다.</summary>
    private static async Task<(CharacterProgress Saved, long[] RewardIds)> PlayJourneyAsync(GatewaySession session)
    {
        var initial = await session.WaitForAsync<CharacterProgress>(PacketId.CharacterProgress, _ => true);
        Require(initial.Level == 7 && initial.Gold == 5000 && initial.MaxHp == 220, "Boss fixture did not load correctly.");

        await EquipShopGearAsync(session);
        await AcceptBossQuestsAsync(session);
        await TravelToCaveAsync(session);
        await FightBothBossesAsync(session);
        await ReturnToVillageAsync(session);
        await CompleteBossQuestsWithReplayAsync(session);
        var rewardIds = await VerifyFinalRewardsAsync(session);
        return (session.CombatProgress, rewardIds);
    }

    private static async Task EquipShopGearAsync(GatewaySession session)
    {
        await session.VisitServiceAsync(102);
        for (var slot = 0; slot < 7; slot++)
        {
            var code = 2106 + slot * 100;
            var purchase = await session.RequestShopAsync(new ShopCommandRequest
            {
                CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy,
                ServiceId = 102, ItemCode = code, Quantity = 1,
            });
            Require(purchase.Result == 0, $"Boss equipment purchase failed: {code}/{purchase.Result}.");

            var inventory = await session.RequestEquipmentAsync();
            var item = inventory.Items.Single(item => item.Code == code);
            await session.ChangeEquipmentAsync(Guid.NewGuid().ToString("N"), (EquipmentSlotCode)slot,
                item.CharacterItemId, inventory.Equipped.Single(equipped => equipped.Slot == slot).Version);
            Console.WriteLine($"Boss equipment ready: {code}.");
        }

        Require((await session.RequestEquipmentAsync()).Gold == 450, "Seven shop purchases did not cost 4550 gold.");
    }

    private static async Task AcceptBossQuestsAsync(GatewaySession session)
    {
        foreach (var questId in BossQuestIds)
        {
            await session.SendQuestAsync(QuestCommand.Accept, questId, Guid.NewGuid().ToString("N"));
            Require((await session.WaitForQuestCommandAsync()).Result == 0, $"Boss quest {questId} acceptance failed.");
        }
    }

    private static async Task TravelToCaveAsync(GatewaySession session)
    {
        await session.MoveToPointAsync(1504, 864);
        await session.CrossPortalAsync(1, 0, 3);
        await session.MoveToPointAsync(2528, 1824);
        await session.CrossPortalAsync(1, 0, 4);
        Console.WriteLine("Boss journey: both quests accepted, seven shop items equipped, cave reached through both portals.");
    }

    private static async Task FightBothBossesAsync(GatewaySession session)
    {
        await session.MoveToPointAsync(864, 1248);
        var golem = await session.FightBossAsync(115, 700);
        Require(golem.Exp == 250 && golem.Gold == 90 && golem.RespawnMs == 60000, "Golem reward mismatch.");

        await session.MoveToPointAsync(2144, 1312);
        var ogre = await session.FightBossAsync(116, 1800);
        Require(ogre.Exp == 600 && ogre.Gold == 220 && ogre.RespawnMs == 120000, "Ogre reward mismatch.");

        await CheckQuestsAsync(session, 1);
    }

    private static async Task ReturnToVillageAsync(GatewaySession session)
    {
        await session.MoveToPointAsync(288, 352);
        await session.CrossPortalAsync(-1, 0, 3);
        await session.MoveToPointAsync(288, 352);
        await session.CrossPortalAsync(-1, 0, 1);
    }

    private static async Task CompleteBossQuestsWithReplayAsync(GatewaySession session)
    {
        foreach (var questId in BossQuestIds)
        {
            var commandId = Guid.NewGuid().ToString("N");
            await session.SendQuestAsync(QuestCommand.Complete, questId, commandId);
            var completed = await session.WaitForQuestCommandAsync();
            Require(completed.Result == 0 && completed.Status == 2, $"Boss quest {questId} completion failed.");

            var before = await session.RequestEquipmentAsync();
            var beforeProgress = session.CombatProgress;
            await session.SendQuestAsync(QuestCommand.Complete, questId, commandId);
            Require((await session.WaitForQuestCommandAsync()).Result == 0, "Quest completion replay failed.");

            var after = await session.RequestEquipmentAsync();
            Require(before.Gold == after.Gold && before.Items.Length == after.Items.Length
                && beforeProgress.Level == session.CombatProgress.Level && beforeProgress.Exp == session.CombatProgress.Exp,
                "Quest replay granted duplicate currency, experience or items.");
        }

        await CheckQuestsAsync(session, 2);
    }

    private static async Task<long[]> VerifyFinalRewardsAsync(GatewaySession session)
    {
        var final = await session.RequestEquipmentAsync();
        Require(final.Gold == 1660, $"Boss journey gold mismatch: {final.Gold}.");
        var rewardIds = new[] { 2509, 2511 }.Select(code => final.Items.Single(item => item.Code == code).CharacterItemId).ToArray();

        await session.VisitServiceAsync(102);
        var boundSale = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Sell,
            ServiceId = 102, CharacterItemId = rewardIds[0], Quantity = 1,
        });
        Require(boundSale.Result == (short)EconomyResult.NotTradable, "Bound boss weapon could be sold.");
        return rewardIds;
    }

    private static async Task VerifyPersistedAfterReentryAsync(Func<Task<GatewaySession>> enter, CharacterProgress saved, long[] rewardIds)
    {
        await using var restored = await enter();
        try
        {
            var progress = await restored.WaitForAsync<CharacterProgress>(PacketId.CharacterProgress, _ => true);
            Require(progress.Level == saved.Level && progress.Exp == saved.Exp && progress.Gold == 1660,
                "Boss progress was not persisted.");
            await CheckQuestsAsync(restored, 2);

            var inventory = await restored.RequestEquipmentAsync();
            Require(rewardIds.All(id => inventory.Items.Count(item => item.CharacterItemId == id) == 1),
                "Boss reward identities changed after reentry.");
            Require(inventory.Equipped.Length == 7
                && inventory.Equipped.All(slot =>
                    inventory.Items.Single(item => item.CharacterItemId == slot.CharacterItemId).ResourceVariant == 6),
                "Equipped shop gear was not persisted.");
            Console.WriteLine(
                $"Boss playthrough passed: two full-health kills, return portals, quest reward replay/binding,"
                + $" persisted equipment/items/quests, Level={progress.Level} Exp={progress.Exp} Gold={progress.Gold}.");
        }
        finally
        {
            await restored.LeaveAsync();
        }
    }

    private static async Task CheckQuestsAsync(GatewaySession session, int status)
    {
        await session.SendQuestAsync(QuestCommand.List, 0, "");
        var quests = await session.WaitForQuestListAsync();
        Require(quests.Result == 0
            && BossQuestIds.All(id => quests.Quests.Any(quest => quest.QuestId == id && quest.Status == status && quest.Progress == 1)),
            "Boss quest progress mismatch.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
