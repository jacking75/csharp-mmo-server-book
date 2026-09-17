using System.Diagnostics;
using MemoryPack;
using Microsoft.Data.Sqlite;
using SharedProtocol;

// 준비 단계만 격리 SQLite에 쓴다. 입장 이후에는 이동·전투·거래·보상을 모두 공개 패킷으로 검증한다.
static class BossPlaythrough
{
    public static async Task PrepareAsync(string databasePath, long characterId, long accountId, string nickname)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MMORPG.slnx"))) root = root.Parent;
        var path = Path.GetFullPath(databasePath);
        var relative = root is null ? "" : Path.GetRelativePath(Path.Combine(root.FullName, ".local-data"), path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length != 3 || !parts[0].StartsWith("content-online-", StringComparison.Ordinal)
            || parts[1] != "sqlite" || parts[2] != "game-world-1.db" || !File.Exists(path))
            throw new InvalidOperationException("Boss fixture requires .local-data/content-online-*/sqlite/game-world-1.db.");

        await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString());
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
        command.CommandText = "UPDATE CharacterRuntime SET Hp=220 WHERE CharacterId=@id AND OwnerEpoch=0 AND StateVersion=0 AND OwnerId IS NULL";
        Require(await command.ExecuteNonQueryAsync() == 1, "Fixture runtime changed concurrently.");
        transaction.Commit();
        Console.WriteLine("Boss fixture: newly created level 7 warrior, 5000 gold; live master stats and rules unchanged.");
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
                var initial = await session.WaitForAsync<CharacterProgress>(PacketId.CharacterProgress, _ => true);
                Require(initial.Level == 7 && initial.Gold == 5000 && initial.MaxHp == 220, "Boss fixture did not load correctly.");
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
                foreach (var questId in new[] { 6, 7 })
                {
                    await session.SendQuestAsync(QuestCommand.Accept, questId, Guid.NewGuid().ToString("N"));
                    Require((await session.WaitForQuestCommandAsync()).Result == 0, $"Boss quest {questId} acceptance failed.");
                }
                await session.MoveToPointAsync(1504, 864);
                await session.CrossPortalAsync(1, 0, 3);
                await session.MoveToPointAsync(2528, 1824);
                await session.CrossPortalAsync(1, 0, 4);
                Console.WriteLine("Boss journey: both quests accepted, seven shop items equipped, cave reached through both portals.");

                await session.MoveToPointAsync(864, 1248);
                var golem = await session.FightBossAsync(115, 700);
                Require(golem.Exp == 250 && golem.Gold == 90 && golem.RespawnMs == 60000, "Golem reward mismatch.");
                await session.MoveToPointAsync(2144, 1312);
                var ogre = await session.FightBossAsync(116, 1800);
                Require(ogre.Exp == 600 && ogre.Gold == 220 && ogre.RespawnMs == 120000, "Ogre reward mismatch.");
                await CheckQuestsAsync(session, 1);

                await session.MoveToPointAsync(288, 352);
                await session.CrossPortalAsync(-1, 0, 3);
                await session.MoveToPointAsync(288, 352);
                await session.CrossPortalAsync(-1, 0, 1);
                foreach (var questId in new[] { 6, 7 })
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
                var final = await session.RequestEquipmentAsync();
                Require(final.Gold == 1660, $"Boss journey gold mismatch: {final.Gold}.");
                rewardIds = new[] { 2509, 2511 }.Select(code => final.Items.Single(item => item.Code == code).CharacterItemId).ToArray();
                await session.VisitServiceAsync(102);
                var boundSale = await session.RequestShopAsync(new ShopCommandRequest
                {
                    CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Sell,
                    ServiceId = 102, CharacterItemId = rewardIds[0], Quantity = 1,
                });
                Require(boundSale.Result == (short)EconomyResult.NotTradable, "Bound boss weapon could be sold.");
                saved = session.CombatProgress;
            }
            catch (Exception error) { failure = error; throw; }
            finally
            {
                try { await session.LeaveAsync(); }
                catch (Exception error) when (failure is not null) { Console.Error.WriteLine($"Cleanup after failed boss check: {error.Message}"); }
            }
        }
        await using var restored = await enter();
        try
        {
            var progress = await restored.WaitForAsync<CharacterProgress>(PacketId.CharacterProgress, _ => true);
            Require(progress.Level == saved.Level && progress.Exp == saved.Exp && progress.Gold == 1660, "Boss progress was not persisted.");
            await CheckQuestsAsync(restored, 2);
            var inventory = await restored.RequestEquipmentAsync();
            Require(rewardIds.All(id => inventory.Items.Count(item => item.CharacterItemId == id) == 1), "Boss reward identities changed after reentry.");
            Require(inventory.Equipped.Length == 7 && inventory.Equipped.All(slot => inventory.Items.Single(item => item.CharacterItemId == slot.CharacterItemId).ResourceVariant == 6), "Equipped shop gear was not persisted.");
            Console.WriteLine($"Boss playthrough passed: two full-health kills, return portals, quest reward replay/binding, persisted equipment/items/quests, Level={progress.Level} Exp={progress.Exp} Gold={progress.Gold}.");
        }
        finally { await restored.LeaveAsync(); }
    }

    private static async Task CheckQuestsAsync(GatewaySession session, int status)
    {
        await session.SendQuestAsync(QuestCommand.List, 0, "");
        var quests = await session.WaitForQuestListAsync();
        Require(quests.Result == 0 && new[] { 6, 7 }.All(id => quests.Quests.Any(quest => quest.QuestId == id && quest.Status == status && quest.Progress == 1)), "Boss quest progress mismatch.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

sealed partial class GatewaySession
{
    private readonly Dictionary<long, NpcEnterData> _combatNpcs = [];
    private PlayerEnterData? _combatSelf;
    private CharacterProgress? _combatProgress;
    public CharacterProgress CombatProgress => _combatProgress ?? throw new InvalidOperationException("No authoritative character progress received.");

    private void RecordCombatState(byte[] packet)
    {
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.CharacterProgress:
                _combatProgress = MemoryPackSerializer.Deserialize<CharacterProgress>(packet);
                break;
            case PacketId.EntityEnter:
                var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet)!;
                foreach (var npc in enter.Npcs) _combatNpcs[npc.NpcId] = npc;
                foreach (var player in enter.Players) if (player.CharacterId == Entry.CharacterId) _combatSelf = player;
                break;
            case PacketId.EntityDelta:
                var delta = MemoryPackSerializer.Deserialize<EntityDelta>(packet)!;
                foreach (var npc in delta.Npcs)
                    if (_combatNpcs.TryGetValue(npc.NpcId, out var current))
                    {
                        current.X = npc.X; current.Y = npc.Y;
                        if (npc.State is not null) current.Hp = npc.State.Hp;
                    }
                foreach (var player in delta.Players)
                    if (player.CharacterId == Entry.CharacterId && player.State is not null && _combatSelf is not null)
                    { _combatSelf.Hp = player.State.Hp; _combatSelf.Dead = player.State.Dead; }
                break;
            case PacketId.MapChanged:
                _combatNpcs.Clear();
                // 내 HP는 맵을 넘겨도 유지된다. 새 지도는 주변 엔티티만 교체한다.
                break;
        }
    }

    public async Task<NpcKilled> FightBossAsync(long npcId, int expectedHp)
    {
        if (!_combatNpcs.TryGetValue(npcId, out var boss) || boss.Hp != expectedHp || boss.MaxHp != expectedHp || _combatSelf is null)
            throw new InvalidOperationException($"Boss {npcId} must start at full HP {expectedHp}: actual={boss?.Hp}/{boss?.MaxHp}, self={_combatSelf?.CharacterId}, seen=[{string.Join(',', _combatNpcs.Keys)}].");
        var watch = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var nextAttack = TimeSpan.Zero;
        var nextSkill = new Dictionary<int, TimeSpan>();
        var minimumHp = _combatSelf.Hp;
        var startingHp = minimumHp;
        var skills = 0;
        while (true)
        {
            if (watch.Elapsed >= nextAttack)
            {
                await SendAsync(new AttackNpcRequest { NpcId = npcId }, PacketId.AttackNpcRequest);
                nextAttack = watch.Elapsed + TimeSpan.FromMilliseconds(650);
            }
            foreach (var (id, cooldown) in new[] { (1002, 15200), (1003, 12200), (1001, 3200), (9001, 20200) })
            {
                if (nextSkill.TryGetValue(id, out var due) && watch.Elapsed < due) continue;
                if (id == 9001 && _combatSelf.Hp > CombatProgress.MaxHp - 20) continue;
                await SendAsync(new UseSkillRequest { SkillId = id, TargetNpcId = id == 1001 ? npcId : 0 }, PacketId.UseSkillRequest);
                nextSkill[id] = watch.Elapsed + TimeSpan.FromMilliseconds(cooldown);
            }
            var packet = await _link.ReceiveAsync(timeout.Token);
            ApplyVision(packet);
            minimumHp = Math.Min(minimumHp, _combatSelf.Hp);
            switch ((PacketId)PacketHeader.ReadId(packet))
            {
                case PacketId.PlayerDied:
                    if (MemoryPackSerializer.Deserialize<PlayerDied>(packet)!.CharacterId == Entry.CharacterId)
                        throw new InvalidOperationException($"Boss {npcId} killed the test warrior after {watch.Elapsed.TotalSeconds:F1}s.");
                    break;
                case PacketId.SkillUsed:
                    var used = MemoryPackSerializer.Deserialize<SkillUsed>(packet)!;
                    if (used.CharacterId != Entry.CharacterId) break;
                    if (used.Result != 0) throw new InvalidOperationException($"Boss skill {used.SkillId} rejected: {used.Result}.");
                    skills++;
                    break;
                case PacketId.NpcKilled:
                    var killed = MemoryPackSerializer.Deserialize<NpcKilled>(packet)!;
                    if (killed.NpcId != npcId) break;
                    if (killed.KillerCharacterId != Entry.CharacterId || killed.InventoryFull || skills == 0 || minimumHp >= startingHp)
                        throw new InvalidOperationException("Boss kill must include real skills, retaliation and successfully granted loot.");
                    Console.WriteLine($"Boss {npcId}: HP {expectedHp}->0, {watch.Elapsed.TotalSeconds:F1}s, player min HP={minimumHp}, successful skills={skills}, Exp={killed.Exp}, Gold={killed.Gold}, drops=[{string.Join(',', killed.ItemCodes)}].");
                    return killed;
            }
        }
    }
}
