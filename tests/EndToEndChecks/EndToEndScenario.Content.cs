using System.Text.Json;
using SharedProtocol;
using static GatewayEntry;
using static JsonResponse;

// 6단계 콘텐츠: 채팅·파티·친구·길드·퀘스트·랭킹·상점·거래·우편과 운영 도구를 두 Gateway 에 걸쳐 확인한다.
sealed partial class EndToEndScenario
{
    /// <summary>콘텐츠 검사에 쓰는 두 사람. 첫째는 주 계정으로 주 Gateway 에, 둘째는 새 계정으로 보조 Gateway 에 붙는다.</summary>
    private sealed record ContentPlayers(
        GatewaySession First,
        long FirstCharacterId,
        GatewaySession Second,
        long SecondAccountId,
        long SecondCharacterId,
        string SecondNickname);

    /// <summary>
    /// 6단계 콘텐츠를 한 번에 확인한다 — 채팅, 파티, 친구·길드, 상점·우편·거래,
    /// 퀘스트, 랭킹.
    ///
    /// 두 세션을 서로 다른 Gateway 에 붙여 두는 것이 요점이다. 채팅과 파티는 "다른 프로세스에 붙어 있는
    /// 사람에게 닿는가"가 전부이고, 그것을 한 Gateway 안에서만 확인하면 아무것도 확인하지 않은 것과 같다.
    /// </summary>
    private async Task VerifyContentFeaturesAsync(long firstCharacterId)
    {
        var secondSuffix = Guid.NewGuid().ToString("N")[..6];
        var (secondAccountId, secondAuthToken, secondNickname, secondCharacterId) = await CreateContentCheckPlayerAsync(secondSuffix);

        var opsKey = Environment.GetEnvironmentVariable("MMORPG_OPS_KEY") ?? Environment.GetEnvironmentVariable("MMORPG_INTERNAL_KEY");
        var opsInternalKey = Environment.GetEnvironmentVariable("MMORPG_OPS_INTERNAL_KEY");
        if (!_options.SkipOps && (string.IsNullOrWhiteSpace(opsKey) || string.IsNullOrWhiteSpace(opsInternalKey)))
        {
            throw new InvalidOperationException(
                "Ops checks require MMORPG_OPS_KEY and MMORPG_OPS_INTERNAL_KEY. Use --skip-ops only for an intentional partial run.");
        }

        if (!_options.SkipOps)
        {
            await SendMailAsync(opsInternalKey!, secondCharacterId);
            // 전투 검사는 NPC 순찰 타이밍에 흔들리지 않도록 두 캐릭터를 목표 순찰로 가까이에 둔 뒤 입장한다.
            await PositionCharacterAsync(opsInternalKey!, firstCharacterId, 1600, 1248);
            await PositionCharacterAsync(opsInternalKey!, secondCharacterId, 1600, 1184);
        }

        var firstEnter = await EnterWorldOneAsync("EnterField content-check first");
        var secondEnter = await RequireSuccessAsync("EnterField content-check second", await PostAsync("EnterField",
            new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, nickName = secondNickname }));
        await using var first = await OpenPrimaryGatewayAsync(firstEnter);
        await using var second = await OpenGatewayEntryAsync(GatewayHost, SecondaryGatewayPort, secondAccountId,
            ReadString(secondEnter, "enterFieldToken"), 1, 1);
        await Task.WhenAll(first.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false),
            second.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false));
        var players = new ContentPlayers(first, firstCharacterId, second, secondAccountId, secondCharacterId, secondNickname);

        if (!_options.SkipOps)
        {
            await VerifyOfflineMailClaimAsync(second);
        }

        await VerifyChatAcrossGatewaysAsync(players, secondSuffix);
        await VerifyPartyAcrossGatewaysAsync(players);
        await VerifyFriendAndGuildAsync(players, secondSuffix);
        await VerifyQuestAsync(players);

        // ---- 랭킹 ----
        await first.SendRankingAsync(RankingBoard.Level, snapshot: false);
        var ranking = await first.WaitForRankingAsync();
        if (ranking.Result != 0)
        {
            throw new InvalidOperationException($"Ranking query failed with result {ranking.Result}.");
        }

        // ---- 상점·거래 ----
        // 값이 오가는 것을 보려면 팔 물건이 있어야 한다. 운영 API로 재료 아이템을 지급해 그것을 쓴다.
        // 운영 키가 없는 환경에서는 이 구간만 건너뛴다.
        if (!_options.SkipOps)
        {
            await VerifyShopAsync(opsKey!, players);
            var (tradable, senderInventory) = await VerifyTradeAsync(players);
            await VerifyItemLossRestoreAsync(opsKey!, players, senderInventory);
            await VerifyTradeCancelledByDisconnectAsync(players, tradable);
        }

        await Task.WhenAll(first.LeaveAsync(), second.LeaveAsync());
        if (!_options.SkipOps)
        {
            await VerifyOfflineCharacterTransferAsync(opsKey!, secondCharacterId, secondNickname);
        }

        Console.WriteLine("Chat, party, friend/guild, shop, trade, quest, and ranking checks passed.");
    }

    /// <summary>콘텐츠 검사의 둘째 사람(남자 전사)을 새 계정으로 만든다.</summary>
    private async Task<(long AccountId, string AuthToken, string Nickname, long CharacterId)> CreateContentCheckPlayerAsync(
        string secondSuffix)
    {
        var secondEmail = $"c6{secondSuffix}@example.com";
        var secondNickname = $"C{secondSuffix}";
        await RequireSuccessAsync("Create content-check account",
            await PostAsync("CreateAccount", new { email = secondEmail, password = Password }));
        var secondLogin = await RequireSuccessAsync("Login content-check account",
            await PostAsync("Login", new { email = secondEmail, password = Password, clientVersion = ClientBuild.Version }));
        var secondAccountId = ReadInt64(secondLogin, "accountId");
        var secondAuthToken = ReadString(secondLogin, "authToken");

        var secondDefaults = await RequireSuccessAsync("Defaults content-check",
            await PostAsync("CharacterCreationDefaults", new { accountId = secondAccountId, authToken = secondAuthToken }));
        var createInfo = CharacterCreateInfo.FromDefaults(secondDefaults.GetProperty("defaults"), secondNickname,
            CharacterBodyType.Male, CharacterClassCode.Warrior);
        await RequireSuccessAsync("Create content-check character", await PostAsync("CreateCharacter", new
        {
            accountId = secondAccountId,
            authToken = secondAuthToken,
            worldId = 1,
            createCharacterInfo = createInfo
        }));

        var secondCharacters = await RequireSuccessAsync("CharacterList content-check",
            await PostAsync("CharacterList", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1 }));
        return (secondAccountId, secondAuthToken, secondNickname, FindCharacterId(secondCharacters, secondNickname));
    }

    private static async Task VerifyOfflineMailClaimAsync(GatewaySession second)
    {
        var mails = await second.RequestMailAsync();
        var offlineMail = mails.Single(mail => mail.Title.StartsWith("e2e-offline-", StringComparison.Ordinal));
        var claimId = Guid.NewGuid().ToString("N");
        var claimed = await second.ClaimMailAsync(offlineMail.MailId, claimId);
        var replayed = await second.ClaimMailAsync(offlineMail.MailId, Guid.NewGuid().ToString("N"));
        if (claimed.Result != 0 || replayed.Result != (short)EconomyResult.AlreadyClaimed)
        {
            throw new InvalidOperationException($"Offline mail claim contract failed: {claimed.Result}/{replayed.Result}.");
        }
    }

    // ---- 채팅: 다른 Gateway 에 붙은 사람에게 닿아야 한다 ----
    private async Task VerifyChatAcrossGatewaysAsync(ContentPlayers players, string secondSuffix)
    {
        var (first, second) = (players.First, players.Second);
        var allText = $"hello-{secondSuffix}";
        await first.SendChatAsync(ChatChannel.All, string.Empty, allText);
        var heardAll = await second.WaitForChatAsync(message => message.Message == allText);
        if (heardAll.SenderName != _nickname)
        {
            throw new InvalidOperationException("Chat sender name was not preserved across gateways.");
        }

        var whisperText = $"psst-{secondSuffix}";
        await second.SendChatAsync(ChatChannel.Whisper, _nickname, whisperText);
        await first.WaitForChatAsync(message => message.Message == whisperText && message.Channel == (byte)ChatChannel.Whisper);
    }

    // ---- 파티: 초대 -> 수락 -> 명단이 양쪽에 도착한다 ----
    private async Task VerifyPartyAcrossGatewaysAsync(ContentPlayers players)
    {
        var (first, second) = (players.First, players.Second);
        await first.SendPartyAsync(PartyCommand.Invite, players.SecondNickname);
        var invite = await second.WaitForPartyInviteAsync();
        if (invite.InviterName != _nickname)
        {
            throw new InvalidOperationException("Party invite did not carry the inviter name.");
        }

        await second.SendPartyAsync(PartyCommand.Accept, string.Empty);
        var partyOnFirst = await first.WaitForPartyStateAsync(state => state.Members.Length == 2);
        var partyOnSecond = await second.WaitForPartyStateAsync(state => state.Members.Length == 2);
        if (partyOnFirst.LeaderCharacterId != players.FirstCharacterId || partyOnSecond.LeaderCharacterId != players.FirstCharacterId)
        {
            throw new InvalidOperationException("Party leader was not the inviter.");
        }

        await first.SendPartyAsync(PartyCommand.Disband, string.Empty);
        await second.WaitForPartyStateAsync(state => state.Members.Length == 0);
    }

    // ---- 친구·길드: DB에 남고, 접속 여부는 Redis가 답한다 ----
    private static async Task VerifyFriendAndGuildAsync(ContentPlayers players, string secondSuffix)
    {
        var (first, second) = (players.First, players.Second);
        await first.SendSocialAsync(SocialCommand.FriendAdd, players.SecondNickname);
        var friends = await first.WaitForSocialAsync(state => state.Friends.Any(friend => friend.CharacterId == players.SecondCharacterId));
        if (!friends.Friends.Single(friend => friend.CharacterId == players.SecondCharacterId).Online)
        {
            throw new InvalidOperationException("Friend list did not report the online state of a connected character.");
        }

        var guildName = $"G{secondSuffix}";
        await first.SendSocialAsync(SocialCommand.GuildCreate, guildName);
        await first.WaitForSocialAsync(state => state.GuildName == guildName && state.GuildMembers.Length == 1);
        await second.SendSocialAsync(SocialCommand.GuildJoin, guildName);
        var joined = await second.WaitForSocialAsync(state => state.GuildName == guildName && state.GuildMembers.Length == 2);
        if (joined.GuildLeaderCharacterId != players.FirstCharacterId)
        {
            throw new InvalidOperationException("Guild leader was not the founder.");
        }
    }

    // ---- 퀘스트: 목록 -> 수락 ----
    private static async Task VerifyQuestAsync(ContentPlayers players)
    {
        var first = players.First;
        await first.SendQuestAsync(QuestCommand.List, 0, string.Empty);
        var quests = await first.WaitForQuestListAsync();
        if (quests.Quests.Length == 0)
        {
            throw new InvalidOperationException("Quest catalog was empty.");
        }

        var firstQuest = quests.Quests.OrderBy(quest => quest.QuestId).First();
        await first.SendQuestAsync(QuestCommand.Accept, firstQuest.QuestId, Guid.NewGuid().ToString("N"));
        var accepted = await first.WaitForQuestCommandAsync();
        if (accepted.Result != 0 || accepted.Status != (int)QuestStatus.Active)
        {
            throw new InvalidOperationException($"Quest accept failed with result {accepted.Result}.");
        }

        if (firstQuest.TargetId == 1)
        {
            await KillQuestTargetsAndCompleteAsync(first, players.FirstCharacterId, firstQuest);
        }
    }

    private static async Task KillQuestTargetsAndCompleteAsync(GatewaySession first, long firstCharacterId, QuestEntry firstQuest)
    {
        for (var kill = 0; kill < firstQuest.TargetCount; kill++)
        {
            if (kill > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5500));
            }

            var killed = await first.KillNpcAsync(107);
            if (killed.KillerCharacterId != firstCharacterId)
            {
                throw new InvalidOperationException("Quest target was killed by an unexpected character.");
            }
        }

        await first.SendQuestAsync(QuestCommand.List, 0, string.Empty);
        var progressed = await first.WaitForQuestListAsync();
        var questProgress = progressed.Quests.Single(progress => progress.QuestId == firstQuest.QuestId);
        if (questProgress.Progress < firstQuest.TargetCount || questProgress.Status != (int)QuestStatus.Completable)
        {
            throw new InvalidOperationException("NPC kills did not make the accepted quest completable.");
        }

        var rewardQuantityBefore = (await first.RequestEquipmentAsync()).Items
            .Where(item => item.Code == firstQuest.RewardItemCode).Sum(item => item.Quantity);
        await first.SendQuestAsync(QuestCommand.Complete, firstQuest.QuestId, Guid.NewGuid().ToString("N"));
        var completed = await first.WaitForQuestCommandAsync();
        if (completed.Result != 0 || completed.Status != (int)QuestStatus.Rewarded)
        {
            throw new InvalidOperationException("Quest completion did not persist its reward.");
        }

        if (firstQuest.RewardItemCode > 0)
        {
            var rewardQuantityAfter = (await first.RequestEquipmentAsync()).Items
                .Where(item => item.Code == firstQuest.RewardItemCode).Sum(item => item.Quantity);
            if (rewardQuantityAfter <= rewardQuantityBefore)
            {
                throw new InvalidOperationException("Quest reward item was not added to inventory.");
            }
        }
    }

    private async Task VerifyShopAsync(string opsKey, ContentPlayers players)
    {
        var first = players.First;
        await GrantItemAsync(opsKey, players.FirstCharacterId, 3001, 2);
        // 지급은 DB를 직접 바꾸므로 Field가 들고 있던 사본을 다시 읽어야 한다.
        // 그 갱신이 인벤토리 응답으로 되돌아오는 것까지가 이 검증이다.
        var refreshed = await first.WaitForAsync<EquipmentInventoryResponse>(PacketId.EquipmentInventoryResponse,
            response => response.State is not null && response.State.Items.Any(item => item.Code == 3001));
        var granted = refreshed.State!.Items.Where(item => item.Code == 3001).ToArray();
        await VerifyOpsToolsAsync(opsKey, first, players.FirstCharacterId);

        var sold = await first.ShopAsync(ShopCommand.Sell, 0, granted[0].CharacterItemId, 1);
        if (sold.Result != 0 || sold.Gold <= 0)
        {
            throw new InvalidOperationException($"Shop sell failed with result {sold.Result}.");
        }

        var bought = await first.ShopAsync(ShopCommand.Buy, 3001, 0, 1);
        if (bought.Result != 0 || bought.Gold >= sold.Gold)
        {
            throw new InvalidOperationException($"Shop buy failed with result {bought.Result}.");
        }
    }

    // 거래는 양쪽이 각자 확정해야 성사된다. 확정 전에는 아무것도 오가지 않아야 한다.
    private async Task<(EquipmentItemData Tradable, EquipmentStateData SenderInventory)> VerifyTradeAsync(ContentPlayers players)
    {
        var (first, second) = (players.First, players.Second);
        var tradable = (await first.RequestEquipmentAsync()).Items.First(item => item.Code == 3001);
        await first.SendTradeAsync(TradeCommand.Request, players.SecondNickname, 0, 0);
        await second.WaitForTradeAsync(state => state.PartnerName == _nickname);
        await second.SendTradeAsync(TradeCommand.Accept, string.Empty, 0, 0);
        await first.WaitForTradeAsync(state => state.Accepted);
        await first.SendTradeAsync(TradeCommand.Offer, string.Empty, tradable.CharacterItemId, 0);
        await second.WaitForTradeAsync(state => state.PartnerItemId == tradable.CharacterItemId);
        await first.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        await second.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        var closed = await second.WaitForTradeAsync(state => state.Closed);
        if (closed.Result != 0)
        {
            throw new InvalidOperationException($"Trade settlement failed with result {closed.Result}.");
        }

        var receiverInventory = await second.RequestEquipmentAsync();
        if (receiverInventory.Items.All(item => item.CharacterItemId != tradable.CharacterItemId))
        {
            throw new InvalidOperationException("Traded item did not move to the partner inventory.");
        }

        var senderInventory = await first.RequestEquipmentAsync();
        if (senderInventory.Items.Any(item => item.CharacterItemId == tradable.CharacterItemId))
        {
            throw new InvalidOperationException("Traded item stayed in the sender inventory.");
        }

        return (tradable, senderInventory);
    }

    /// <summary>아이템을 버려 게임 로그에 "잃음"을 남긴 뒤, 그 근거로 복구하면 한 번만 되돌아오는지 본다.</summary>
    private async Task VerifyItemLossRestoreAsync(string opsKey, ContentPlayers players, EquipmentStateData senderInventory)
    {
        if (string.IsNullOrWhiteSpace(_options.LogDatabasePath))
        {
            throw new InvalidOperationException("Ops restore success check requires --log-db.");
        }

        var first = players.First;
        var discardItem = senderInventory.Items.First(item => item.Code == 3001);
        var quantityBeforeLoss = senderInventory.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity);
        var discarded = await first.DiscardItemAsync(discardItem.CharacterItemId);
        if (discarded.Result != 0)
        {
            throw new InvalidOperationException($"Item loss setup failed with result {discarded.Result}.");
        }

        var eventId = await WaitForItemLossEventAsync(_options.LogDatabasePath, players.FirstCharacterId, 3001);
        await RestoreAndRequireSuccessAsync(opsKey, players.FirstCharacterId, eventId);
        await RestoreAndRequireSuccessAsync(opsKey, players.FirstCharacterId, eventId);
        await first.WaitForAsync<EquipmentInventoryResponse>(PacketId.EquipmentInventoryResponse,
            response => response.State.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity) == quantityBeforeLoss);
        await Task.Delay(250);

        var afterReplay = await first.RequestEquipmentAsync();
        if (afterReplay.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity) != quantityBeforeLoss)
        {
            throw new InvalidOperationException("Replaying one loss event restored the item more than once.");
        }
    }

    /// <summary>확정 직전에 상대가 끊기면 내놓았던 아이템은 그대로 남고, 재개한 사람이 나가면 거래가 취소된다.</summary>
    private async Task VerifyTradeCancelledByDisconnectAsync(ContentPlayers players, EquipmentItemData tradable)
    {
        var (first, second) = (players.First, players.Second);
        var receiverItem = (await second.RequestEquipmentAsync()).Items.First(item => item.CharacterItemId == tradable.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Request, _nickname, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerName == players.SecondNickname);
        await first.SendTradeAsync(TradeCommand.Accept, string.Empty, 0, 0);
        await second.WaitForTradeAsync(state => state.Accepted);
        await second.SendTradeAsync(TradeCommand.Offer, string.Empty, receiverItem.CharacterItemId, 0);
        await first.WaitForTradeAsync(state => state.PartnerItemId == receiverItem.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerConfirmed);

        var secondResumeToken = second.Entry.ResumeToken;
        second.AbortConnection();
        await Task.Delay(500);
        await using var resumedSecond = await ResumeGatewayEntryAsync(GatewayHost, SecondaryGatewayPort,
            players.SecondAccountId, secondResumeToken, players.SecondCharacterId);
        var inventoryAfterCancel = await resumedSecond.RequestEquipmentAsync();
        if (inventoryAfterCancel.Items.All(item => item.CharacterItemId != receiverItem.CharacterItemId))
        {
            throw new InvalidOperationException("Trade disconnect moved or lost the offered item.");
        }

        await resumedSecond.LeaveAsync();
        var cancelled = await first.WaitForTradeAsync(state => state.Closed);
        if (cancelled.Result != (short)EconomyResult.Unavailable)
        {
            throw new InvalidOperationException($"Trade disconnect was not cancelled when the resumed player left: {cancelled.Result}.");
        }

        await first.LeaveAsync();
    }

    private async Task VerifyOfflineCharacterTransferAsync(string opsKey, long secondCharacterId, string secondNickname)
    {
        using var transfer = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/character/transfer", new
        {
            worldId = 1, characterId = secondCharacterId, targetAccountId = _accountId,
            requestId = Guid.NewGuid().ToString("N"), reason = "e2e offline transfer",
        });
        transfer.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await transfer.Content.ReadAsStringAsync());
        if (ReadInt32(body.RootElement, "result") != 0)
        {
            throw new InvalidOperationException("Offline character transfer did not succeed.");
        }

        var transferred = await RequireSuccessAsync("CharacterList after offline transfer",
            await PostAsync("CharacterList", new { accountId = _accountId, authToken = _authToken, worldId = 1 }));
        if (!ContainsNickname(transferred, secondNickname))
        {
            throw new InvalidOperationException("Transferred character did not appear in the target account.");
        }
    }
}
