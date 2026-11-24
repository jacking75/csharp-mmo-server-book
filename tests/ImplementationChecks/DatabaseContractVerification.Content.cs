using DBWorkerServer;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;

// 콘텐츠: 거래·골드·상점·우편·친구·GM·이상 보고·퀘스트가 동시성과 재전송 아래에서 한 번만 일어나는지 본다.
internal static partial class DatabaseContractVerification
{
    /// <summary>거래 정산에 참여하는 두 캐릭터와, 정산 전에 각자 잡아 둔 writer lease.</summary>
    private sealed record TradeParties(long LeftId, string LeftOwner, long LeftEpoch, long RightId, string RightOwner, long RightEpoch)
    {
        public TradeSettleRequestData Trade(long leftCharacter, long leftItem, long rightCharacter, long rightItem,
            long leftGold = 0, long rightGold = 0, string? commandId = null)
        {
            var leftIsLeft = leftCharacter == LeftId;
            return new TradeSettleRequestData
            {
                WorldId = 1,
                CommandId = commandId ?? Guid.NewGuid().ToString("N"),
                LeftCharacterId = leftCharacter,
                LeftOwnerId = leftIsLeft ? LeftOwner : RightOwner,
                LeftOwnerEpoch = leftIsLeft ? LeftEpoch : RightEpoch,
                LeftCharacterItemId = leftItem,
                LeftGold = leftGold,
                RightCharacterId = rightCharacter,
                RightOwnerId = leftIsLeft ? RightOwner : LeftOwner,
                RightOwnerEpoch = leftIsLeft ? RightEpoch : LeftEpoch,
                RightCharacterItemId = rightItem,
                RightGold = rightGold,
            };
        }
    }

    private static async Task VerifyContentContractsAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory allConnections, long accountId)
    {
        var worldOptions = CreateWorldOptions(source, "Game1");
        worldOptions.Connections["Log"] = source.Connections["Log"];
        var connections = new RelationalConnectionFactory(Options.Create(worldOptions));
        // PostgreSQL의 첫 연결·계획 수립까지 포함해도 계약 시나리오 중 lease가 우연히 만료되지 않게 한다.
        var options = new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 60, InventoryCapacity = 64 };
        var characters = new CharacterRepository(connections, dialect, options);
        var leftId = await CreateCharacterAsync(characters, 1, accountId, $"L{Guid.NewGuid():N}"[..8]);
        var rightId = await CreateCharacterAsync(characters, 1, accountId + 1, $"R{Guid.NewGuid():N}"[..8]);
        Require(leftId > 0 && rightId > 0, "content contract: content character setup failed.");

        await SeedContentMasterAsync(allConnections, dialect);
        var (leftItemId, rightItemId) = await GiveTradeItemsAsync(allConnections, dialect, leftId, rightId);

        using var contentLoggers = LoggerFactory.Create(builder => builder.AddConsole());
        var economy = new EconomyRepository(connections, dialect, options, contentLoggers.CreateLogger<EconomyRepository>());
        // 쓰기 트랜잭션이 실제로 Serializable로 도는지 DB에 묻는 시작 검사. 세 엔진 모두 통과해야 한다.
        await using (var isolationConnection = await allConnections.OpenAsync("Game1"))
        {
            await dialect.VerifyWriteIsolationAsync(isolationConnection);
        }

        var parties = await AcquireTradePartiesAsync(characters, leftId, rightId);
        await VerifyTradeSettlementAsync(economy, parties, leftItemId, rightItemId);
        await VerifyBoundItemTradeAsync(allConnections, dialect, economy, parties, leftItemId);
        await VerifyGoldTradeAsync(allConnections, dialect, economy, parties);
        await VerifyShopAndMailExactlyOnceAsync(economy, parties);
        await VerifyFriendTransactionsAsync(connections, allConnections, dialect, characters, parties, accountId);

        var gm = new GmRepository(connections, dialect, options, contentLoggers.CreateLogger<GmRepository>());
        await VerifyGmTransferWithExpiredLeaseAsync(allConnections, dialect, gm, rightId, accountId);
        await VerifyAnomalyUpsertAsync(connections, allConnections, dialect, leftId, accountId);
        await VerifyQuestAndGmGrantAsync(connections, dialect, options, gm, parties);
    }

    private static async Task SeedContentMasterAsync(IRelationalConnectionFactory allConnections, IDatabaseDialect dialect)
    {
        var q = dialect.QuoteIdentifier;
        await using var master = await allConnections.OpenAsync("Master");
        await ExecuteAsync(master, $"UPDATE {q("Item")} SET {q("Price")}=10,{q("Tradable")}=1 WHERE {q("Code")} IN (2101,2102)");
        await ExecuteAsync(master,
            $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},"
            + $"{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")})"
            + $" VALUES (2104,'Hat','Contract Hat',0,0,1,10,2,0,4,4)");
        await ExecuteAsync(master,
            $"INSERT INTO {q("Quest")} ({q("QuestId")},{q("Name")},{q("Kind")},{q("TargetId")},{q("TargetCount")},"
            + $"{q("RequiredLevel")},{q("RewardExp")},{q("RewardGold")},{q("RewardItemCode")},{q("Enabled")}) "
            + $"SELECT 7001,'Contract Quest',0,1,1,1,1,1,0,1 WHERE NOT EXISTS (SELECT 1 FROM {q("Quest")} WHERE {q("QuestId")}=7001)");
    }

    /// <summary>두 캐릭터에게 골드 10과 거래할 아이템을 하나씩 준다. 준 아이템 번호를 돌려준다.</summary>
    private static async Task<(long LeftItemId, long RightItemId)> GiveTradeItemsAsync(IRelationalConnectionFactory allConnections,
        IDatabaseDialect dialect, long leftId, long rightId)
    {
        var q = dialect.QuoteIdentifier;
        await using var game = await allConnections.OpenAsync("Game1");
        await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=10 WHERE {q("CharacterId")} IN (@left,@right)",
            ("@left", leftId), ("@right", rightId));
        await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2101,1)",
            ("@id", leftId));
        await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2102,1)",
            ("@id", rightId));

        var leftItemId = Convert.ToInt64(await ScalarAsync(game,
            $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2101"
            + $" ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", leftId)));
        var rightItemId = Convert.ToInt64(await ScalarAsync(game,
            $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2102"
            + $" ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", rightId)));
        return (leftItemId, rightItemId);
    }

    // 거래 정산은 두 캐릭터 모두의 writer lease(주인·epoch)를 확인한다. 정산 전에 둘 다 lease를 잡는다.
    private static async Task<TradeParties> AcquireTradePartiesAsync(CharacterRepository characters, long leftId, long rightId)
    {
        var owner = "field:v07";
        var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = leftId, OwnerId = owner, RequestId = Guid.NewGuid().ToString("N"),
        }, CancellationToken.None);
        Require(acquired.Result == 0 && acquired.Data is not null, "content contract: runtime acquire failed.");
        var ownerEpoch = acquired.Data!.OwnerEpoch;

        var rightOwner = "field:v07-right";
        var rightAcquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = rightId, OwnerId = rightOwner, RequestId = Guid.NewGuid().ToString("N"),
        }, CancellationToken.None);
        Require(rightAcquired.Result == 0 && rightAcquired.Data is not null, "content contract: right runtime acquire failed.");
        var rightEpoch = rightAcquired.Data!.OwnerEpoch;

        return new TradeParties(leftId, owner, ownerEpoch, rightId, rightOwner, rightEpoch);
    }

    private static async Task VerifyTradeSettlementAsync(EconomyRepository economy, TradeParties parties, long leftItemId, long rightItemId)
    {
        var (leftId, rightId) = (parties.LeftId, parties.RightId);

        // lease를 잃은(epoch가 낡은) Field의 정산은 거절된다. 낡은 Field가 새 writer의 캐릭터를 바꾸면 안 된다.
        var staleTrade = parties.Trade(leftId, leftItemId, rightId, rightItemId);
        staleTrade.LeftOwnerEpoch = parties.LeftEpoch + 100;
        var staleResult = await economy.TradeSettleAsync(staleTrade, CancellationToken.None);
        Require(staleResult.Result == (int)EconomyResult.Unavailable,
            $"content contract: stale-epoch trade was settled. Result={staleResult.Result}");

        var tradeA = economy.TradeSettleAsync(parties.Trade(leftId, leftItemId, rightId, rightItemId), CancellationToken.None);
        var tradeB = economy.TradeSettleAsync(parties.Trade(rightId, rightItemId, leftId, leftItemId), CancellationToken.None);
        var trades = await Task.WhenAll(tradeA, tradeB);
        Require(trades.Count(result => result.Result == 0) == 1
            && trades.Count(result => result.Result == (int)EconomyResult.NotFound) == 1,
            $"content contract: trade lock/order contract failed: {string.Join(',', trades.Select(result => result.Result))}");
    }

    // 귀속(Tradable=0) 아이템은 거래에 내놓을 수 없다. 위 거래로 2101은 오른쪽 캐릭터 소유가 됐다.
    private static async Task VerifyBoundItemTradeAsync(IRelationalConnectionFactory allConnections, IDatabaseDialect dialect,
        EconomyRepository economy, TradeParties parties, long leftItemId)
    {
        var q = dialect.QuoteIdentifier;
        var leftId = parties.LeftId;
        long boundItemId;
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game,
                $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2103,1)",
                ("@id", leftId));
            boundItemId = Convert.ToInt64(await ScalarAsync(game,
                $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2103"
                + $" ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", leftId)));
        }

        var boundTrade = await economy.TradeSettleAsync(
            parties.Trade(leftId, boundItemId, parties.RightId, leftItemId), CancellationToken.None);
        Require(boundTrade.Result == (int)EconomyResult.NotFound, $"content contract: bound item was tradable. Result={boundTrade.Result}");
    }

    private static async Task VerifyGoldTradeAsync(IRelationalConnectionFactory allConnections, IDatabaseDialect dialect,
        EconomyRepository economy, TradeParties parties)
    {
        var q = dialect.QuoteIdentifier;
        var (leftId, rightId) = (parties.LeftId, parties.RightId);

        // 같은 CommandId로 정산을 다시 보내면(응답 유실 뒤 재전송) 영수증이 첫 결과를 재생한다. 골드가 두 번 오가지 않는다.
        var goldCommand = Guid.NewGuid().ToString("N");
        var goldTrade = await economy.TradeSettleAsync(
            parties.Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 2, commandId: goldCommand), CancellationToken.None);
        var goldReplay = await economy.TradeSettleAsync(
            parties.Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 2, commandId: goldCommand), CancellationToken.None);
        Require(goldTrade.Result == 0 && goldReplay.Result == 0,
            $"content contract: gold trade or its replay failed. Results={goldTrade.Result},{goldReplay.Result}");

        await using var game = await allConnections.OpenAsync("Game1");
        async Task<long> GoldOfAsync(long characterId)
        {
            var gold = await ScalarAsync(game, $"SELECT {q("Gold")} FROM {q("Character")} WHERE {q("CharacterId")}=@id",
                ("@id", characterId));
            return Convert.ToInt64(gold);
        }

        // 두 캐릭터 모두 시작 골드 10. right가 left에게 2를 주면 left 12, right 8.
        Require(await GoldOfAsync(leftId) == 12 && await GoldOfAsync(rightId) == 8,
            "content contract: replayed gold trade moved gold more than once.");

        // Character.Gold >= 0 제약. 세 엔진 모두 음수를 거절해야 한다.
        var negativeRejected = false;
        try
        {
            await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=-5 WHERE {q("CharacterId")}=@id", ("@id", leftId));
        }
        catch (Exception)
        {
            negativeRejected = true;
        }

        Require(negativeRejected, "content contract: negative Character.Gold was accepted by the database.");

        // 가산 오버플로: long 범위를 넘기는 거래는 조용히 음수로 돌지 않고 GoldLimit으로 거절되며 골드는 그대로다.
        await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=9223372036854775800 WHERE {q("CharacterId")}=@id",
            ("@id", leftId));
        var overflow = await economy.TradeSettleAsync(
            parties.Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 8), CancellationToken.None);
        Require(overflow.Result == (int)EconomyResult.GoldLimit && await GoldOfAsync(leftId) == 9223372036854775800,
            $"content contract: gold overflow was not rejected. Result={overflow.Result}");
        await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=12 WHERE {q("CharacterId")}=@id", ("@id", leftId));
    }

    private static async Task VerifyShopAndMailExactlyOnceAsync(EconomyRepository economy, TradeParties parties)
    {
        ShopCommandRequestData Purchase() => new()
        {
            WorldId = 1, CharacterId = parties.LeftId, OwnerId = parties.LeftOwner, OwnerEpoch = parties.LeftEpoch,
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ItemCode = 2104, Quantity = 1, ServiceId = 102
        };

        var purchases = await Task.WhenAll(
            economy.ShopAsync(Purchase(), CancellationToken.None),
            economy.ShopAsync(Purchase(), CancellationToken.None));
        Require(purchases.Count(result => result.Result == 0) == 1
            && purchases.Count(result => result.Result == (int)EconomyResult.NotEnoughGold) == 1,
            $"content contract: concurrent shop purchase spent gold more than once."
            + $" Results={string.Join(',', purchases.Select(result => result.Result))}");

        var sent = await economy.MailSendAsync(new MailSendRequestData
        {
            WorldId = 1, CharacterId = parties.LeftId, CommandId = Guid.NewGuid().ToString("N"), SenderName = "ops",
            Title = "contract", Body = "v07", Gold = 5, ExpiresInDays = 1,
        }, CancellationToken.None);
        var mails = await economy.MailListAsync(
            new MailListRequestData { WorldId = 1, CharacterId = parties.LeftId }, CancellationToken.None);
        var mail = mails.Data!.Mails.Single(entry => entry.Title == "contract");

        MailClaimRequestData Claim() => new()
        {
            WorldId = 1, CharacterId = parties.LeftId, MailId = mail.MailId, OwnerId = parties.LeftOwner, OwnerEpoch = parties.LeftEpoch,
            CommandId = Guid.NewGuid().ToString("N")
        };

        var claims = await Task.WhenAll(
            economy.MailClaimAsync(Claim(), CancellationToken.None),
            economy.MailClaimAsync(Claim(), CancellationToken.None));
        Require(sent.Result == 0 && claims.Count(result => result.Result == 0) == 1
            && claims.Count(result => result.Result == (int)EconomyResult.AlreadyClaimed) == 1,
            $"content contract: mail claim was not exactly once. Sent={sent.Result}"
            + $" Claims={string.Join(',', claims.Select(result => result.Result))}");
    }

    private static async Task VerifyFriendTransactionsAsync(RelationalConnectionFactory connections,
        IRelationalConnectionFactory allConnections, IDatabaseDialect dialect, CharacterRepository characters, TradeParties parties,
        long accountId)
    {
        var q = dialect.QuoteIdentifier;
        var (leftId, rightId) = (parties.LeftId, parties.RightId);
        var social = new SocialRepository(connections, dialect);

        async Task<string> RightNicknameAsync()
            => (await characters.ListAsync(accountId + 1, CancellationToken.None)).Data!.Characters.Single().Nickname;

        var friend = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendAdd, Target = await RightNicknameAsync(),
        }, CancellationToken.None);
        Require(friend.Result == 0 && friend.Data!.Friends.Single().CharacterId == rightId,
            "content contract: symmetric friend transaction failed.");

        var removedFriend = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendRemove, Target = await RightNicknameAsync(),
        }, CancellationToken.None);
        Require(removedFriend.Result == 0, "content contract: friend rollback setup failed.");

        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game,
                $"INSERT INTO {q("Friend")} ({q("CharacterId")},{q("FriendCharacterId")},{q("CreatedAtUnixMs")}) VALUES (@right,@left,0)",
                ("@right", rightId), ("@left", leftId));
        }

        var asymmetricDuplicate = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendAdd, Target = await RightNicknameAsync(),
        }, CancellationToken.None);
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            var forwardRows = await ScalarAsync(game,
                $"SELECT COUNT(*) FROM {q("Friend")} WHERE {q("CharacterId")}=@left AND {q("FriendCharacterId")}=@right",
                ("@left", leftId), ("@right", rightId));
            Require(asymmetricDuplicate.Result == (int)SocialResult.AlreadyExists && Convert.ToInt32(forwardRows) == 0,
                "content contract: friend second-insert failure left a one-way friendship.");
        }
    }

    private static async Task VerifyGmTransferWithExpiredLeaseAsync(IRelationalConnectionFactory allConnections, IDatabaseDialect dialect,
        GmRepository gm, long rightId, long accountId)
    {
        var q = dialect.QuoteIdentifier;
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game,
                $"UPDATE {q("CharacterRuntime")} SET {q("OwnerId")}='dead-field',{q("LeaseExpiresAtUnixMs")}=0"
                + $" WHERE {q("CharacterId")}=@id",
                ("@id", rightId));
        }

        var transfer = await gm.TransferCharacterAsync(new GmCharacterTransferRequest
        {
            WorldId = 1, CharacterId = rightId, TargetAccountId = accountId + 2,
            RequestId = Guid.NewGuid().ToString("N"), Reason = "v07",
        }, CancellationToken.None);
        Require(transfer.Result == 0, $"content contract: expired lease blocked GM transfer. Result={transfer.Result}");
    }

    private static async Task VerifyAnomalyUpsertAsync(RelationalConnectionFactory connections, IRelationalConnectionFactory allConnections,
        IDatabaseDialect dialect, long leftId, long accountId)
    {
        var q = dialect.QuoteIdentifier;
        var anomalies = new AnomalyRepository(connections, dialect, NullLogger<AnomalyRepository>.Instance);
        var report = new AnomalyReportRequest { WorldId = 1, AccountId = accountId, CharacterId = leftId, Kind = "v07-race" };
        var reported = await Task.WhenAll(
            anomalies.ReportAsync(report, CancellationToken.None),
            anomalies.ReportAsync(report, CancellationToken.None));
        Require(reported.All(result => result), "content contract: concurrent anomaly upsert failed.");

        await using var log = await allConnections.OpenAsync("Log");
        var occurrences = await ScalarAsync(log,
            $"SELECT {q("Occurrences")} FROM {q("AnomalyReport")}"
            + $" WHERE {q("WorldId")}=1 AND {q("CharacterId")}=@id AND {q("Kind")}='v07-race'",
            ("@id", leftId));
        Require(Convert.ToInt32(occurrences) == 2, "content contract: anomaly occurrences were not accumulated.");
    }

    private static async Task VerifyQuestAndGmGrantAsync(RelationalConnectionFactory connections, IDatabaseDialect dialect,
        DbWorkerOptions options, GmRepository gm, TradeParties parties)
    {
        var quests = new QuestRepository(connections, dialect, options);
        var acceptedQuest = await quests.AcceptAsync(new QuestCommandRequestData
        {
            WorldId = 1, CharacterId = parties.LeftId, QuestId = 7001, CommandId = Guid.NewGuid().ToString("N"),
            OwnerId = parties.LeftOwner, OwnerEpoch = parties.LeftEpoch,
        }, CancellationToken.None);
        Require(acceptedQuest.Result == 0, "content contract: quest accept contract failed.");

        var combat = new CombatRepository(connections, dialect, options, quests);
        Require((await combat.CatalogAsync(CancellationToken.None)).Result == 0, "content contract: combat repository contract failed.");

        var grantRequest = new GmItemGrantRequest
        {
            WorldId = 1, CharacterId = parties.LeftId, ItemCode = 2101, Quantity = 1,
            RequestId = Guid.NewGuid().ToString("N"), Reason = "v07",
        };
        var firstGrant = await gm.GrantItemAsync(grantRequest, CancellationToken.None);
        var replayedGrant = await gm.GrantItemAsync(grantRequest, CancellationToken.None);
        Require(firstGrant.Result == 0 && replayedGrant.Result == 0 && firstGrant.RequestId == replayedGrant.RequestId,
            "content contract: GM grant receipt replay failed.");
    }
}
