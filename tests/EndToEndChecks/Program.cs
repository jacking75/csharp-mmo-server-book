using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using MemoryPack;
using SharedProtocol;

var loginUrl = new Uri(GetArgument(args, "--login-url", "http://127.0.0.1:25211/"));
var gatewayHost = GetArgument(args, "--gateway-host", "127.0.0.1");
var gatewayPort = int.Parse(GetArgument(args, "--gateway-port", "25215"));
var secondaryGatewayPort = int.Parse(GetArgument(args, "--gateway-secondary-port", "25216"));
var suffix = Guid.NewGuid().ToString("N")[..6];
var email = $"e2e{suffix}@example.com";
var password = "E2ePass123!";
var nickname = $"E{suffix}";
var worldTwoOnly = args.Contains("--world2-only", StringComparer.Ordinal);
var worldTwoTicketFile = GetArgument(args, "--world2-ticket-file", string.Empty);
var ticketToConsume = GetArgument(args, "--ticket", string.Empty);
var ticketAccountId = long.TryParse(GetArgument(args, "--account-id", string.Empty), out var parsedAccountId) ? parsedAccountId : 0;
var disconnectReadyFile = GetArgument(args, "--disconnect-ready-file", string.Empty);

using var http = new HttpClient { BaseAddress = loginUrl, Timeout = TimeSpan.FromSeconds(10) };

if (!string.IsNullOrWhiteSpace(ticketToConsume))
{
    if (ticketAccountId <= 0)
        throw new InvalidOperationException("--account-id must be supplied with --ticket.");

    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, ticketAccountId, ticketToConsume, 2, 1);
    Console.WriteLine("World 2 prepared ticket entry and normal leave check passed.");
    return;
}

await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email, password }));
var login = await RequireSuccessAsync("Login", await PostAsync("Login", new { email, password, clientVersion = ClientBuild.Version }));
var accountId = ReadInt64(login, "accountId");
var authToken = ReadString(login, "authToken");
var worlds = await RequireSuccessAsync("WorldList", await PostAsync("WorldList", new { accountId, authToken }));
if (worlds.GetProperty("worldList").GetArrayLength() < 2)
    throw new InvalidOperationException("WorldList did not return both local worlds.");

var defaults = await RequireSuccessAsync("CharacterCreationDefaults", await PostAsync("CharacterCreationDefaults", new { accountId, authToken }));
var look = defaults.GetProperty("defaults");
var createInfo = new
{
    nickname,
    bodyType = (byte)CharacterBodyType.Female,
    classCode = (byte)CharacterClassCode.Archer,
    eye = ReadInt32(look, "eye"),
    hairStyle = ReadInt32(look, "hairStyle"),
    mustache = ReadInt32(look, "mustache"),
    cloak = ReadInt32(look, "cloak"),
    pants = ReadInt32(look, "pants"),
    dress = ReadInt32(look, "dress"),
    armor = ReadInt32(look, "armor"),
    helmet = ReadInt32(look, "helmet")
};

if (worldTwoOnly || !string.IsNullOrWhiteSpace(worldTwoTicketFile))
{
    await RequireSuccessAsync("CreateCharacter world 2", await PostAsync("CreateCharacter", new { accountId, authToken, worldId = 2, createCharacterInfo = createInfo }));
    var worldTwoOnlyEnter = await RequireSuccessAsync("EnterField world 2", await PostAsync("EnterField", new { accountId, authToken, worldId = 2, nickName = nickname }));
    if (!string.IsNullOrWhiteSpace(worldTwoTicketFile))
    {
        await File.WriteAllTextAsync(worldTwoTicketFile, JsonSerializer.Serialize(new WorldTwoTicket(accountId, ReadString(worldTwoOnlyEnter, "enterFieldToken"))));
        Console.WriteLine("World 2 field ticket prepared.");
        return;
    }

    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, accountId, ReadString(worldTwoOnlyEnter, "enterFieldToken"), 2, 1);
    Console.WriteLine("World 2 entry and normal leave check passed.");
    return;
}

await RequireSuccessAsync("CreateCharacter world 1", await PostAsync("CreateCharacter", new { accountId, authToken, worldId = 1, createCharacterInfo = createInfo }));
await RequireSuccessAsync("CreateCharacter world 2", await PostAsync("CreateCharacter", new { accountId, authToken, worldId = 2, createCharacterInfo = createInfo with { nickname = $"W{suffix}" } }));
var worldOneCharacters = await RequireSuccessAsync("CharacterList world 1", await PostAsync("CharacterList", new { accountId, authToken, worldId = 1 }));
var worldTwoCharacters = await RequireSuccessAsync("CharacterList world 2", await PostAsync("CharacterList", new { accountId, authToken, worldId = 2 }));
if (!ContainsNickname(worldOneCharacters, nickname) || ContainsNickname(worldTwoCharacters, nickname))
    throw new InvalidOperationException("Character world isolation check failed.");
var worldOneCharacterId = FindCharacterId(worldOneCharacters, nickname);
var worldOneCharacter = FindCharacter(worldOneCharacters, nickname);
if (ReadInt32(worldOneCharacter, "bodyType") != (byte)CharacterBodyType.Female
    || ReadInt32(worldOneCharacter, "classCode") != (byte)CharacterClassCode.Archer)
    throw new InvalidOperationException("Character body type and class were not preserved by CharacterList.");

if (!string.IsNullOrWhiteSpace(disconnectReadyFile))
{
    var disconnectEnter = await RequireSuccessAsync("EnterField for disconnect check", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using var disconnectSession = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(disconnectEnter, "enterFieldToken"), 1, 1);
    await disconnectSession.WaitForSnapshotAsync([worldOneCharacterId], requireNpc: true);
    await File.WriteAllTextAsync(disconnectReadyFile, JsonSerializer.Serialize(new { accountId, characterId = worldOneCharacterId }));
    await disconnectSession.WaitForDisconnectAsync();
    Console.WriteLine("Active Gateway session disconnect check passed.");
    return;
}

var enter = await RequireSuccessAsync("EnterField", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
var ticket = ReadString(enter, "enterFieldToken");
await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, accountId, ticket);
var concurrentEnter = await RequireSuccessAsync("EnterField for concurrent ticket check", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
await VerifySingleTicketConsumptionAsync(gatewayHost, gatewayPort, secondaryGatewayPort, accountId, ReadString(concurrentEnter, "enterFieldToken"));
var worldTwoEnter = await RequireSuccessAsync("EnterField world 2", await PostAsync("EnterField", new { accountId, authToken, worldId = 2, nickName = $"W{suffix}" }));
await VerifyGatewayEntryAndLeaveAsync(gatewayHost, 25217, accountId, ReadString(worldTwoEnter, "enterFieldToken"), 2, 1);
await VerifyMultiGatewaySnapshotsAndNpcAsync(worldOneCharacterId);
await VerifyContentFeaturesAsync(worldOneCharacterId);
// 채널 검사도 포털 전이보다 먼저 한다. 캐릭터가 맵 1(보통 맵)에 있어야 "고른 채널로 들어간다"를 볼 수 있다 —
// 맵 2는 인스턴스 맵이라 채널을 사람이 고르지 않고 서버가 배정한다(X01).
await VerifyChannelSelectionAsync();
// 재개 검사는 포털 전이보다 먼저 한다. 전이 검사가 캐릭터를 맵 2에 두고 끝나기 때문이다.
await VerifySessionResumeAsync(worldOneCharacterId);
await VerifyPortalTransferAndReentryAsync(worldOneCharacterId);

Console.WriteLine("Local HTTP, world isolation, multi-Gateway admission, and normal leave checks passed.");

async Task<JsonElement> PostAsync(string path, object body)
{
    using var response = await http.PostAsJsonAsync(path, body);
    response.EnsureSuccessStatusCode();
    using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
    return document.RootElement.Clone();
}

static async Task<JsonElement> RequireSuccessAsync(string operation, JsonElement response)
{
    if (ReadInt32(response, "result") != 0)
        throw new InvalidOperationException($"{operation} returned a non-success result.");
    return await Task.FromResult(response);
}

/// <summary>
/// 같은 맵의 다른 채널로 들어가지는지 본다(X01).
///
/// 채널마다 Field 프로세스가 따로 있고, 그 목록은 설정이 아니라 등록소에서 온다(X02).
/// Field 는 자기 채널이 아닌 입장을 거절하므로, 입장 응답의 채널이 요청한 값과 같다는 것이
/// 곧 "Gateway 가 그 채널의 Field 로 라우팅했다"는 증거다.
/// </summary>
async Task VerifyChannelSelectionAsync()
{
    var openChannels = worlds.GetProperty("worldList").EnumerateArray()
        .First(world => ReadInt32(world, "id") == 1)
        .GetProperty("channels").EnumerateArray().Select(channel => channel.GetInt32()).ToArray();
    if (openChannels.Length < 2)
        throw new InvalidOperationException($"World 1 is serving {openChannels.Length} channel(s); the channel check needs at least two.");

    foreach (var channelId in openChannels)
    {
        var channelEnter = await RequireSuccessAsync($"EnterField channel {channelId}",
            await PostAsync("EnterField", new { accountId, authToken, worldId = 1, channelId, nickName = nickname }));
        if (ReadInt32(channelEnter, "channelId") != channelId)
            throw new InvalidOperationException($"EnterField assigned channel {ReadInt32(channelEnter, "channelId")} instead of {channelId}.");

        await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(channelEnter, "enterFieldToken"), 1, 1);
        if (session.Entry.ChannelId != channelId)
            throw new InvalidOperationException($"Field entry reported channel {session.Entry.ChannelId} instead of {channelId}.");
        await session.LeaveAsync();
    }

    // 열려 있지 않은 채널은 입장 자체가 거절돼야 한다. 통과시키면 Gateway 가 라우트를 못 찾아 조용히 실패한다.
    var closed = await PostAsync("EnterField", new { accountId, authToken, worldId = 1, channelId = openChannels.Max() + 7, nickName = nickname });
    if (ReadInt32(closed, "result") == 0)
        throw new InvalidOperationException("EnterField accepted a channel that no Field is serving.");

    Console.WriteLine($"Channel selection check passed for channels [{string.Join(", ", openChannels)}].");
}

/// <summary>
/// 끊긴 세션이 재개 토큰으로 이어 붙는지 본다(N05).
/// 로그인부터 다시 하지 않고, 캐릭터가 월드에 그대로 남아 있어야 한다.
/// </summary>
async Task VerifySessionResumeAsync(long characterId)
{
    var enter = await RequireSuccessAsync("EnterField for resume check", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(enter, "enterFieldToken"), 1, 1);
    var resumeToken = session.Entry.ResumeToken;
    if (string.IsNullOrWhiteSpace(resumeToken))
        throw new InvalidOperationException("Field entry did not issue a resume token.");
    await session.WaitForSnapshotAsync([characterId], requireNpc: false);

    // 퇴장을 알리지 않고 연결만 끊는다. 서버는 유예 시간 동안 캐릭터를 붙잡고 있어야 한다.
    session.AbortConnection();

    await using var resumed = await ResumeGatewayEntryAsync(gatewayHost, gatewayPort, accountId, resumeToken, characterId);
    // 재개하면 서버가 시야를 처음부터 다시 보내므로 내 캐릭터가 Enter로 돌아와야 한다.
    var vision = await resumed.WaitForSnapshotAsync([characterId], requireNpc: false);
    if (vision.MapId != 1) throw new InvalidOperationException("Resumed session did not return to the same map.");

    // 같은 토큰을 두 번 쓸 수 없어야 한다. 이미 이어 붙였으므로 남은 토큰은 무효다.
    if (await CanResumeAsync(gatewayHost, gatewayPort, accountId, resumeToken))
        throw new InvalidOperationException("A resume token was accepted twice.");

    await resumed.LeaveAsync();
    Console.WriteLine("Session resume check passed.");
}

async Task VerifyMultiGatewaySnapshotsAndNpcAsync(long firstCharacterId)
{
    var secondSuffix = Guid.NewGuid().ToString("N")[..6];
    var secondEmail = $"e2e{secondSuffix}@example.com";
    var secondNickname = $"P{secondSuffix}";
    await RequireSuccessAsync("Create second account", await PostAsync("CreateAccount", new { email = secondEmail, password }));
    var secondLogin = await RequireSuccessAsync("Login second account", await PostAsync("Login", new { email = secondEmail, password, clientVersion = ClientBuild.Version }));
    var secondAccountId = ReadInt64(secondLogin, "accountId");
    var secondAuthToken = ReadString(secondLogin, "authToken");
    var secondDefaults = await RequireSuccessAsync("CharacterCreationDefaults second account", await PostAsync("CharacterCreationDefaults", new { accountId = secondAccountId, authToken = secondAuthToken }));
    var secondLook = secondDefaults.GetProperty("defaults");
    var secondCreateInfo = new
    {
        nickname = secondNickname,
        bodyType = (byte)CharacterBodyType.Female,
        classCode = (byte)CharacterClassCode.Mage,
        eye = ReadInt32(secondLook, "eye"),
        hairStyle = ReadInt32(secondLook, "hairStyle"),
        mustache = ReadInt32(secondLook, "mustache"),
        cloak = ReadInt32(secondLook, "cloak"),
        pants = ReadInt32(secondLook, "pants"),
        dress = ReadInt32(secondLook, "dress"),
        armor = ReadInt32(secondLook, "armor"),
        helmet = ReadInt32(secondLook, "helmet")
    };
    await RequireSuccessAsync("Create second world 1 character", await PostAsync("CreateCharacter", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, createCharacterInfo = secondCreateInfo }));
    var secondCharacters = await RequireSuccessAsync("CharacterList second account", await PostAsync("CharacterList", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1 }));
    var secondCharacterId = FindCharacterId(secondCharacters, secondNickname);

    var firstEnter = await RequireSuccessAsync("EnterField first multi-Gateway player", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    var secondEnter = await RequireSuccessAsync("EnterField second multi-Gateway player", await PostAsync("EnterField", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, nickName = secondNickname }));
    await using var first = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(firstEnter, "enterFieldToken"), 1, 1);
    await using var second = await OpenGatewayEntryAsync(gatewayHost, secondaryGatewayPort, secondAccountId, ReadString(secondEnter, "enterFieldToken"), 1, 1);

    var expectedPlayers = new[] { firstCharacterId, secondCharacterId };
    var snapshots = await Task.WhenAll(first.WaitForSnapshotAsync(expectedPlayers, requireNpc: true), second.WaitForSnapshotAsync(expectedPlayers, requireNpc: true));
    if (snapshots.Any(snapshot => snapshot.MapId != 1))
        throw new InvalidOperationException("Multi-Gateway clients did not receive the expected vision state.");
    var firstAppearance = snapshots[0].Players.Single(player => player.CharacterId == firstCharacterId).Appearance;
    var secondAppearance = snapshots[1].Players.Single(player => player.CharacterId == secondCharacterId).Appearance;
    if (firstAppearance.BodyType != (byte)CharacterBodyType.Female || firstAppearance.ClassCode != (byte)CharacterClassCode.Archer
        || secondAppearance.BodyType != (byte)CharacterBodyType.Female || secondAppearance.ClassCode != (byte)CharacterClassCode.Mage)
        throw new InvalidOperationException("Entity enter did not preserve server character appearance identity.");

    var inventory = await first.RequestEquipmentAsync();
    if (inventory.Items.Length != 21 || inventory.Equipped.Length != 7)
        throw new InvalidOperationException("Server equipment inventory did not contain the expected starter equipment.");
    var weaponSlot = inventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
    var replacement = inventory.Items.Single(item => item.Slot == (byte)EquipmentSlotCode.Weapon
        && item.CharacterItemId != weaponSlot.CharacterItemId && item.ResourceVariant == 2);
    var commandId = Guid.NewGuid().ToString("N");
    var changed = await first.ChangeEquipmentAsync(commandId, EquipmentSlotCode.Weapon,
        replacement.CharacterItemId, weaponSlot.Version);
    var changedWeapon = changed.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
    if (changedWeapon.CharacterItemId != replacement.CharacterItemId || changedWeapon.Version != weaponSlot.Version + 1
        || changed.Appearance.Weapon != replacement.ResourceVariant)
        throw new InvalidOperationException("Equipment change response did not contain the committed weapon appearance.");
    var observed = await second.WaitForAppearanceAsync(firstCharacterId, replacement.ResourceVariant);
    if (observed.Version != changed.Appearance.Version)
        throw new InvalidOperationException("Remote appearance version did not match the committed equipment state.");

    await Task.WhenAll(first.LeaveAsync(), second.LeaveAsync());

    var reenter = await RequireSuccessAsync("EnterField after equipment change", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using var reconnected = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(reenter, "enterFieldToken"), 1, 1);
    var restoredSnapshot = await reconnected.WaitForSnapshotAsync([firstCharacterId], requireNpc: true);
    var restoredAppearance = restoredSnapshot.Players.Single(player => player.CharacterId == firstCharacterId).Appearance;
    var restoredInventory = await reconnected.RequestEquipmentAsync();
    var restoredWeapon = restoredInventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
    if (restoredWeapon.CharacterItemId != replacement.CharacterItemId
        || restoredInventory.Appearance.Weapon != replacement.ResourceVariant
        || restoredAppearance.Weapon != replacement.ResourceVariant)
        throw new InvalidOperationException("Equipment appearance was not restored after reconnecting.");
    await reconnected.LeaveAsync();
}

/// <summary>
/// 6단계 콘텐츠를 한 번에 확인한다 — 채팅(C01), 파티(C02), 친구·길드(C03), 상점·우편·거래(C04),
/// 퀘스트(C05), 랭킹(C06).
///
/// 두 세션을 서로 다른 Gateway 에 붙여 두는 것이 요점이다. 채팅과 파티는 "다른 프로세스에 붙어 있는
/// 사람에게 닿는가"가 전부이고, 그것을 한 Gateway 안에서만 확인하면 아무것도 확인하지 않은 것과 같다.
/// </summary>
async Task VerifyContentFeaturesAsync(long firstCharacterId)
{
    var secondSuffix = Guid.NewGuid().ToString("N")[..6];
    var secondEmail = $"c6{secondSuffix}@example.com";
    var secondNickname = $"C{secondSuffix}";
    await RequireSuccessAsync("Create content-check account", await PostAsync("CreateAccount", new { email = secondEmail, password }));
    var secondLogin = await RequireSuccessAsync("Login content-check account", await PostAsync("Login", new { email = secondEmail, password, clientVersion = ClientBuild.Version }));
    var secondAccountId = ReadInt64(secondLogin, "accountId");
    var secondAuthToken = ReadString(secondLogin, "authToken");
    var secondDefaults = await RequireSuccessAsync("Defaults content-check", await PostAsync("CharacterCreationDefaults", new { accountId = secondAccountId, authToken = secondAuthToken }));
    var look = secondDefaults.GetProperty("defaults");
    await RequireSuccessAsync("Create content-check character", await PostAsync("CreateCharacter", new
    {
        accountId = secondAccountId,
        authToken = secondAuthToken,
        worldId = 1,
        createCharacterInfo = new
        {
            nickname = secondNickname,
            bodyType = (byte)CharacterBodyType.Male,
            classCode = (byte)CharacterClassCode.Warrior,
            eye = ReadInt32(look, "eye"),
            hairStyle = ReadInt32(look, "hairStyle"),
            mustache = ReadInt32(look, "mustache"),
            cloak = ReadInt32(look, "cloak"),
            pants = ReadInt32(look, "pants"),
            dress = ReadInt32(look, "dress"),
            armor = ReadInt32(look, "armor"),
            helmet = ReadInt32(look, "helmet")
        }
    }));
    var secondCharacters = await RequireSuccessAsync("CharacterList content-check", await PostAsync("CharacterList", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1 }));
    var secondCharacterId = FindCharacterId(secondCharacters, secondNickname);

    var firstEnter = await RequireSuccessAsync("EnterField content-check first", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    var secondEnter = await RequireSuccessAsync("EnterField content-check second", await PostAsync("EnterField", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, nickName = secondNickname }));
    await using var first = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(firstEnter, "enterFieldToken"), 1, 1);
    await using var second = await OpenGatewayEntryAsync(gatewayHost, secondaryGatewayPort, secondAccountId, ReadString(secondEnter, "enterFieldToken"), 1, 1);
    await Task.WhenAll(first.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false),
        second.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false));

    // ---- 채팅(C01): 다른 Gateway 에 붙은 사람에게 닿아야 한다 ----
    var allText = $"hello-{secondSuffix}";
    await first.SendChatAsync(ChatChannel.All, string.Empty, allText);
    var heardAll = await second.WaitForChatAsync(message => message.Message == allText);
    if (heardAll.SenderName != nickname) throw new InvalidOperationException("Chat sender name was not preserved across gateways.");

    var whisperText = $"psst-{secondSuffix}";
    await second.SendChatAsync(ChatChannel.Whisper, nickname, whisperText);
    await first.WaitForChatAsync(message => message.Message == whisperText && message.Channel == (byte)ChatChannel.Whisper);

    // ---- 파티(C02): 초대 -> 수락 -> 명단이 양쪽에 도착한다 ----
    await first.SendPartyAsync(PartyCommand.Invite, secondNickname);
    var invite = await second.WaitForPartyInviteAsync();
    if (invite.InviterName != nickname) throw new InvalidOperationException("Party invite did not carry the inviter name.");
    await second.SendPartyAsync(PartyCommand.Accept, string.Empty);
    var partyOnFirst = await first.WaitForPartyStateAsync(state => state.Members.Length == 2);
    var partyOnSecond = await second.WaitForPartyStateAsync(state => state.Members.Length == 2);
    if (partyOnFirst.LeaderCharacterId != firstCharacterId || partyOnSecond.LeaderCharacterId != firstCharacterId)
        throw new InvalidOperationException("Party leader was not the inviter.");
    await first.SendPartyAsync(PartyCommand.Disband, string.Empty);
    await second.WaitForPartyStateAsync(state => state.Members.Length == 0);

    // ---- 친구·길드(C03): DB에 남고, 접속 여부는 Redis가 답한다 ----
    await first.SendSocialAsync(SocialCommand.FriendAdd, secondNickname);
    var friends = await first.WaitForSocialAsync(state => state.Friends.Any(friend => friend.CharacterId == secondCharacterId));
    if (!friends.Friends.Single(friend => friend.CharacterId == secondCharacterId).Online)
        throw new InvalidOperationException("Friend list did not report the online state of a connected character.");

    var guildName = $"G{secondSuffix}";
    await first.SendSocialAsync(SocialCommand.GuildCreate, guildName);
    await first.WaitForSocialAsync(state => state.GuildName == guildName && state.GuildMembers.Length == 1);
    await second.SendSocialAsync(SocialCommand.GuildJoin, guildName);
    var joined = await second.WaitForSocialAsync(state => state.GuildName == guildName && state.GuildMembers.Length == 2);
    if (joined.GuildLeaderCharacterId != firstCharacterId)
        throw new InvalidOperationException("Guild leader was not the founder.");

    // ---- 퀘스트(C05): 목록 -> 수락 ----
    await first.SendQuestAsync(QuestCommand.List, 0, string.Empty);
    var quests = await first.WaitForQuestListAsync();
    if (quests.Quests.Length == 0) throw new InvalidOperationException("Quest catalog was empty.");
    var firstQuest = quests.Quests.OrderBy(quest => quest.QuestId).First();
    await first.SendQuestAsync(QuestCommand.Accept, firstQuest.QuestId, Guid.NewGuid().ToString("N"));
    var accepted = await first.WaitForQuestCommandAsync();
    if (accepted.Result != 0 || accepted.Status != (int)QuestStatus.Active)
        throw new InvalidOperationException($"Quest accept failed with result {accepted.Result}.");

    // ---- 랭킹(C06) ----
    await first.SendRankingAsync(RankingBoard.Level, snapshot: false);
    var ranking = await first.WaitForRankingAsync();
    if (ranking.Result != 0) throw new InvalidOperationException($"Ranking query failed with result {ranking.Result}.");

    // ---- 상점·거래(C04) ----
    // 값이 오가는 것을 보려면 팔 물건이 있어야 한다. 운영 API(O05)로 재료 아이템을 지급해 그것을 쓴다.
    // 운영 키가 없는 환경에서는 이 구간만 건너뛴다.
    var opsKey = Environment.GetEnvironmentVariable("MMORPG_OPS_KEY") ?? Environment.GetEnvironmentVariable("MMORPG_INTERNAL_KEY");
    if (!string.IsNullOrWhiteSpace(opsKey))
    {
        await GrantItemAsync(opsKey, firstCharacterId, 3001, 2);
        // 지급은 DB를 직접 바꾸므로 Field가 들고 있던 사본을 다시 읽어야 한다(O05).
        // 그 갱신이 인벤토리 응답으로 되돌아오는 것까지가 이 검증이다.
        var refreshed = await first.WaitForAsync<EquipmentInventoryResponse>(PacketId.EquipmentInventoryResponse,
            response => response.State is not null && response.State.Items.Any(item => item.Code == 3001));
        var granted = refreshed.State!.Items.Where(item => item.Code == 3001).ToArray();

        var sold = await first.ShopAsync(ShopCommand.Sell, 0, granted[0].CharacterItemId, 1);
        if (sold.Result != 0 || sold.Gold <= 0) throw new InvalidOperationException($"Shop sell failed with result {sold.Result}.");
        var bought = await first.ShopAsync(ShopCommand.Buy, 3001, 0, 1);
        if (bought.Result != 0 || bought.Gold >= sold.Gold) throw new InvalidOperationException($"Shop buy failed with result {bought.Result}.");

        // 거래는 양쪽이 각자 확정해야 성사된다. 확정 전에는 아무것도 오가지 않아야 한다.
        var tradable = (await first.RequestEquipmentAsync()).Items.First(item => item.Code == 3001);
        await first.SendTradeAsync(TradeCommand.Request, secondNickname, 0, 0);
        await second.WaitForTradeAsync(state => state.PartnerName == nickname);
        await second.SendTradeAsync(TradeCommand.Accept, string.Empty, 0, 0);
        await first.WaitForTradeAsync(state => state.Accepted);
        await first.SendTradeAsync(TradeCommand.Offer, string.Empty, tradable.CharacterItemId, 0);
        await second.WaitForTradeAsync(state => state.PartnerItemId == tradable.CharacterItemId);
        await first.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        await second.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        var closed = await second.WaitForTradeAsync(state => state.Closed);
        if (closed.Result != 0) throw new InvalidOperationException($"Trade settlement failed with result {closed.Result}.");

        var receiverInventory = await second.RequestEquipmentAsync();
        if (receiverInventory.Items.All(item => item.CharacterItemId != tradable.CharacterItemId))
            throw new InvalidOperationException("Traded item did not move to the partner inventory.");
        var senderInventory = await first.RequestEquipmentAsync();
        if (senderInventory.Items.Any(item => item.CharacterItemId == tradable.CharacterItemId))
            throw new InvalidOperationException("Traded item stayed in the sender inventory.");
    }

    await Task.WhenAll(first.LeaveAsync(), second.LeaveAsync());
    Console.WriteLine("Chat, party, friend/guild, shop, trade, quest, and ranking checks passed.");
}

/// <summary>운영 API로 아이템을 지급한다(O05). 거래·상점 검증이 쓸 물건을 만드는 용도다.</summary>
async Task GrantItemAsync(string opsKey, long characterId, int itemCode, int quantity)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "ops/item")
    {
        Content = JsonContent.Create(new { WorldId = 1, CharacterId = characterId, ItemCode = itemCode, Quantity = quantity, RequestId = Guid.NewGuid().ToString("N"), Reason = "e2e" }),
    };
    request.Headers.Add("X-Ops-Key", opsKey);
    request.Headers.Add("X-Ops-Actor", "e2e");
    using var response = await http.SendAsync(request);
    response.EnsureSuccessStatusCode();
}

async Task VerifyPortalTransferAndReentryAsync(long characterId)
{
    var enter = await RequireSuccessAsync("EnterField for portal transfer", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(enter, "enterFieldToken"), 1, 1);
    // 마을 스폰(1312, 896)에서 동굴 포털(2176, 1280)까지 걸어간다. 두 구간 모두 장식물을 피해 가는 경로다.
    var sequence = await session.MoveForAsync(0, 0, 1, TimeSpan.FromMilliseconds(1600));
    await session.MoveForAsync(sequence, 1, 0, TimeSpan.FromSeconds(4));
    await session.WaitForMapChangedAsync(2);
    await session.LeaveAsync();

    var reenter = await RequireSuccessAsync("EnterField after portal transfer", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, accountId, ReadString(reenter, "enterFieldToken"), 1, 2);
    Console.WriteLine($"Portal transfer and Map 2 re-entry check passed for character {characterId}.");
}

static async Task VerifyGatewayEntryAndLeaveAsync(string host, int port, long accountId, string ticket, int expectedWorldId = 1, int expectedMapId = 1)
{
    await using var session = await OpenGatewayEntryAsync(host, port, accountId, ticket, expectedWorldId, expectedMapId);
    await session.LeaveAsync();
}

static async Task VerifySingleTicketConsumptionAsync(string host, int firstPort, int secondPort, long accountId, string ticket)
{
    using var first = new TcpClient();
    using var second = new TcpClient();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await first.ConnectAsync(host, firstPort, timeout.Token);
    await second.ConnectAsync(host, secondPort, timeout.Token);
    await using var firstStream = first.GetStream();
    await using var secondStream = second.GetStream();

    var packet = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
    PacketHeader.Write(packet, PacketId.LoginRequest);
    await Task.WhenAll(firstStream.WriteAsync(packet, timeout.Token).AsTask(), secondStream.WriteAsync(packet, timeout.Token).AsTask());

    var firstResultTask = ReadAdmissionResultAsync(firstStream, timeout.Token);
    var secondResultTask = ReadAdmissionResultAsync(secondStream, timeout.Token);
    var results = await Task.WhenAll(firstResultTask, secondResultTask);
    if (results.Count(result => result.Accepted) != 1)
        throw new InvalidOperationException("A single field ticket was not consumed exactly once.");

    var accepted = results[0].Accepted ? (Stream: firstStream, Result: results[0]) : (Stream: secondStream, Result: results[1]);
    if (accepted.Result.Field is not { Result: 0, WorldId: 1, MapId: 1 })
        throw new InvalidOperationException("The accepted concurrent ticket did not enter the expected Field.");

    var leaveRequest = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
    PacketHeader.Write(leaveRequest, PacketId.LeaveFieldRequest);
    await accepted.Stream.WriteAsync(leaveRequest, timeout.Token);
    await RequireLeaveAcknowledgementAsync(accepted.Stream, timeout.Token);
}

static async Task<AdmissionResult> ReadAdmissionResultAsync(NetworkStream stream, CancellationToken token)
{
    var loginSucceeded = false;
    while (true)
    {
        var packet = await ReadPacketAsync(stream, token);
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.LoginResponse:
                var login = MemoryPackSerializer.Deserialize<LoginResponse>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid login response.");
                if (login.Result != 0) return new AdmissionResult(false, null);
                loginSucceeded = true;
                break;
            case PacketId.FieldEnterResponse:
                var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                return new AdmissionResult(loginSucceeded && field.Result == 0, field);
            case PacketId.ForceClose:
                return new AdmissionResult(false, null);
        }
    }
}

/// <summary>재개 토큰으로 다시 붙는다. 성공하면 Gateway가 입장 응답을 이어서 보낸다(N05).</summary>
static async Task<GatewaySession> ResumeGatewayEntryAsync(string host, int port, long accountId, string resumeToken, long expectedCharacterId)
{
    var client = new TcpClient();
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await client.ConnectAsync(host, port, timeout.Token);
        var stream = client.GetStream();
        var request = MemoryPackSerializer.Serialize(new ResumeRequest { AccountId = accountId, ResumeToken = resumeToken });
        PacketHeader.Write(request, PacketId.ResumeRequest);
        await stream.WriteAsync(request, timeout.Token);

        var resumeAccepted = false;
        while (true)
        {
            var packet = await ReadPacketAsync(stream, timeout.Token);
            switch ((PacketId)PacketHeader.ReadId(packet))
            {
                case PacketId.ResumeResponse:
                    var response = MemoryPackSerializer.Deserialize<ResumeResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid resume response.");
                    if (response.Result != 0) throw new InvalidOperationException($"Gateway rejected the resume token. Result={response.Result}.");
                    resumeAccepted = true;
                    break;
                case PacketId.FieldEnterResponse:
                    var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                    if (!resumeAccepted || field.Result != 0 || field.CharacterId != expectedCharacterId)
                        throw new InvalidOperationException($"Resumed session returned an unexpected character. Result={field.Result}, Character={field.CharacterId}.");
                    return new GatewaySession(client, stream) { Entry = field };
                case PacketId.ForceClose:
                    throw new InvalidOperationException("Gateway closed the resumed session.");
            }
        }
    }
    catch
    {
        client.Dispose();
        throw;
    }
}

/// <summary>이미 쓴 토큰이 거절되는지 확인한다. 거절이 정상이므로 예외를 성공으로 읽는다.</summary>
static async Task<bool> CanResumeAsync(string host, int port, long accountId, string resumeToken)
{
    try
    {
        await using var session = await ResumeGatewayEntryAsync(host, port, accountId, resumeToken, 0);
        return true;
    }
    catch (Exception exception) when (exception is InvalidOperationException or IOException or SocketException or OperationCanceledException)
    {
        return false;
    }
}

static async Task<GatewaySession> OpenGatewayEntryAsync(string host, int port, long accountId, string ticket, int expectedWorldId, int expectedMapId)
{
    var client = new TcpClient();
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(host, port, timeout.Token);
        var stream = client.GetStream();
        var loginRequest = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
        PacketHeader.Write(loginRequest, PacketId.LoginRequest);
        await stream.WriteAsync(loginRequest, timeout.Token);

        var loginSucceeded = false;
        while (true)
        {
            var packet = await ReadPacketAsync(stream, timeout.Token);
            switch ((PacketId)PacketHeader.ReadId(packet))
            {
                case PacketId.LoginResponse:
                    var login = MemoryPackSerializer.Deserialize<LoginResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid login response.");
                    loginSucceeded = login.Result == 0;
                    break;
                case PacketId.FieldEnterResponse:
                    var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                    if (!loginSucceeded || field.Result != 0 || field.WorldId != expectedWorldId || field.MapId != expectedMapId)
                        throw new InvalidOperationException($"Gateway entered an unexpected Field. Result={field.Result}, World={field.WorldId}, Map={field.MapId}, expected World={expectedWorldId}, Map={expectedMapId}.");
                    if (field.MapDataVersion <= 0)
                        throw new InvalidOperationException("Field entry did not carry the map data version.");
                    return new GatewaySession(client, stream) { Entry = field };
                case PacketId.ForceClose:
                    throw new InvalidOperationException("Gateway rejected the field ticket.");
            }
        }
    }
    catch
    {
        client.Dispose();
        throw;
    }
}

static async Task RequireLeaveAcknowledgementAsync(NetworkStream stream, CancellationToken token)
{
    while (true)
    {
        var packet = await ReadPacketAsync(stream, token);
        if ((PacketId)PacketHeader.ReadId(packet) != PacketId.LeaveFieldResponse) continue;
        var leave = MemoryPackSerializer.Deserialize<LeaveFieldResponse>(packet)
            ?? throw new InvalidOperationException("Gateway returned an invalid leave response.");
        if (leave.Result != 0) throw new InvalidOperationException("Gateway leave was not acknowledged.");
        return;
    }
}

static async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken token)
{
    var header = new byte[PacketHeader.Size];
    await ReadExactlyAsync(stream, header, token);
    var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
    if (size is < PacketHeader.Size or > PacketHeader.MaxFrameSize)
        throw new InvalidOperationException("Gateway returned an invalid frame length.");

    var packet = new byte[size];
    Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
    await ReadExactlyAsync(stream, packet.AsMemory(PacketHeader.Size), token);
    return packet;
}

static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token)
{
    var offset = 0;
    while (offset < buffer.Length)
    {
        var read = await stream.ReadAsync(buffer[offset..], token);
        if (read == 0) throw new IOException("Gateway closed the connection.");
        offset += read;
    }
}

static bool ContainsNickname(JsonElement response, string nickname)
    => response.GetProperty("characterInfoList").EnumerateArray().Any(character => ReadString(character, "nickName") == nickname);

static long FindCharacterId(JsonElement response, string nickname) => response.GetProperty("characterInfoList")
    .EnumerateArray()
    .Where(character => ReadString(character, "nickName") == nickname)
    .Select(character => ReadInt64(character, "characterId"))
    .Single();

static JsonElement FindCharacter(JsonElement response, string nickname) => response.GetProperty("characterInfoList")
    .EnumerateArray()
    .Single(character => ReadString(character, "nickName") == nickname);

static int ReadInt32(JsonElement element, string property) => element.GetProperty(property).GetInt32();
static long ReadInt64(JsonElement element, string property) => element.GetProperty(property).GetInt64();
static string ReadString(JsonElement element, string property) => element.GetProperty(property).GetString()
    ?? throw new InvalidOperationException($"Response property {property} is missing.");

static string GetArgument(string[] arguments, string name, string fallback)
{
    var index = Array.IndexOf(arguments, name);
    return index >= 0 && index < arguments.Length - 1 ? arguments[index + 1] : fallback;
}

readonly record struct AdmissionResult(bool Accepted, FieldEnterResponse? Field);

/// <summary>클라이언트가 Enter·Delta·Leave를 쌓아 만든 "지금 보이는 것".</summary>
sealed record VisionState(int MapId, PlayerEnterData[] Players);
readonly record struct WorldTwoTicket(long AccountId, string Ticket);

sealed class GatewaySession(TcpClient client, NetworkStream stream) : IAsyncDisposable
{
    private readonly TcpClient _client = client;
    private readonly NetworkStream _stream = stream;
    private bool _left;

    /// <summary>입장 응답. 재개 토큰이 여기 실려 온다(N05).</summary>
    public FieldEnterResponse Entry { get; init; } = new();

    /// <summary>서버에 알리지 않고 연결만 끊는다. 지하철에서 신호가 끊긴 것과 같은 상황을 만든다.</summary>
    public void AbortConnection()
    {
        _left = true;
        _client.Client.Close(0);
        _client.Close();
    }
    private string _lastSnapshot = "no vision packet received";

    // 시야는 Enter로 들어오고 Leave로 빠진다. 그래서 클라이언트가 "지금 무엇이 보이는가"를 직접 들고 있어야 한다(N02).
    private readonly Dictionary<long, PlayerEnterData> _visiblePlayers = [];
    private readonly HashSet<long> _visibleNpcs = [];
    private int _mapId;

    /// <summary>요청한 캐릭터가 모두 시야에 들어올 때까지 Enter·Delta·Leave를 받아 가시 집합을 만든다.</summary>
    public async Task<VisionState> WaitForSnapshotAsync(long[] characterIds, bool requireNpc)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(_stream, timeout.Token);
                ApplyVision(packet);
                _lastSnapshot = $"Self={Entry.CharacterId}@({Entry.SpawnX},{Entry.SpawnY}) Map={_mapId}, "
                    + $"Players=[{string.Join(',', _visiblePlayers.Values.Select(player => $"{player.CharacterId}@({player.X},{player.Y})"))}], Npcs={_visibleNpcs.Count}";
                if (characterIds.All(_visiblePlayers.ContainsKey) && (!requireNpc || _visibleNpcs.Count > 0))
                    return new VisionState(_mapId, _visiblePlayers.Values.ToArray());
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Expected vision state was not received. Expected=[{string.Join(',', characterIds)}] RequireNpc={requireNpc} Seen={_lastSnapshot}");
        }
    }

    private void ApplyVision(byte[] packet)
    {
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.EntityEnter:
                var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid entity enter packet.");
                _mapId = enter.MapId;
                foreach (var player in enter.Players) _visiblePlayers[player.CharacterId] = player;
                foreach (var npc in enter.Npcs) _visibleNpcs.Add(npc.NpcId);
                break;
            case PacketId.EntityLeave:
                var leave = MemoryPackSerializer.Deserialize<EntityLeave>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid entity leave packet.");
                foreach (var characterId in leave.Players) _visiblePlayers.Remove(characterId);
                foreach (var npcId in leave.Npcs) _visibleNpcs.Remove(npcId);
                break;
            case PacketId.EntityDelta:
                var delta = MemoryPackSerializer.Deserialize<EntityDelta>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid entity delta packet.");
                _mapId = delta.MapId;
                break;
            case PacketId.MapChanged:
                // 맵이 바뀌면 클라이언트 화면은 비워야 한다. 새 맵의 엔티티는 전부 Enter로 다시 온다.
                _visiblePlayers.Clear();
                _visibleNpcs.Clear();
                break;
        }
    }

    public async Task LeaveAsync()
    {
        if (_left) return;
        var request = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
        PacketHeader.Write(request, PacketId.LeaveFieldRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _stream.WriteAsync(request, timeout.Token);
        while (true)
        {
            var packet = await ReadPacketAsync(_stream, timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.LeaveFieldResponse) continue;
            var leave = MemoryPackSerializer.Deserialize<LeaveFieldResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid leave response.");
            if (leave.Result != 0) throw new InvalidOperationException("Gateway leave was not acknowledged.");
            _left = true;
            return;
        }
    }

    public async Task<EquipmentStateData> RequestEquipmentAsync()
    {
        await SendAsync(new EquipmentInventoryRequest(), PacketId.EquipmentInventoryRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await ReadPacketAsync(_stream, timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.EquipmentInventoryResponse) continue;
            var response = MemoryPackSerializer.Deserialize<EquipmentInventoryResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid equipment inventory response.");
            if (response.Result != 0) throw new InvalidOperationException($"Equipment inventory request failed. Result={response.Result}.");
            return response.State;
        }
    }

    public async Task<EquipmentStateData> ChangeEquipmentAsync(string commandId, EquipmentSlotCode slot,
        long characterItemId, long expectedVersion)
    {
        await SendAsync(new ChangeEquipmentRequest
        {
            CommandId = commandId,
            Slot = (byte)slot,
            CharacterItemId = characterItemId,
            ExpectedVersion = expectedVersion,
        }, PacketId.ChangeEquipmentRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await ReadPacketAsync(_stream, timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ChangeEquipmentResponse) continue;
            var response = MemoryPackSerializer.Deserialize<ChangeEquipmentResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid equipment change response.");
            if (response.CommandId != commandId || response.Result != 0)
                throw new InvalidOperationException($"Equipment change failed. Result={response.Result}, CommandId={response.CommandId}.");
            return response.State;
        }
    }

    public async Task<PlayerAppearance> WaitForAppearanceAsync(long characterId, int expectedWeapon)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await ReadPacketAsync(_stream, timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.AppearanceChanged) continue;
            var changed = MemoryPackSerializer.Deserialize<AppearanceChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid appearance change event.");
            if (changed.CharacterId == characterId && changed.Appearance.Weapon == expectedWeapon)
                return changed.Appearance;
        }
    }

    public async Task WaitForDisconnectAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                _ = await ReadPacketAsync(_stream, timeout.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("Gateway session remained connected after the injected failure.");
        }
    }

    public async Task<uint> MoveForAsync(uint sequence, sbyte directionX, sbyte directionY, TimeSpan duration)
    {
        var deadline = DateTimeOffset.UtcNow + duration;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var request = MemoryPackSerializer.Serialize(new MoveInput { Sequence = ++sequence, DirectionX = directionX, DirectionY = directionY });
            PacketHeader.Write(request, PacketId.MoveInput);
            await _stream.WriteAsync(request);
            await Task.Delay(100);
        }
        return sequence;
    }

    public async Task WaitForMapChangedAsync(int expectedMapId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await ReadPacketAsync(_stream, timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.MapChanged) continue;
            var changed = MemoryPackSerializer.Deserialize<MapChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid map change response.");
            if (changed.MapId != expectedMapId)
                throw new InvalidOperationException($"Gateway transferred to map {changed.MapId}, expected {expectedMapId}.");
            return;
        }
    }

    // ---- 6단계 콘텐츠 헬퍼 (C01~C06) --------------------------------------------------------
    //
    // 세션에는 시야 패킷이 끊임없이 흘러들어오므로, 기다리는 쪽은 원하는 번호가 나올 때까지 흘려보내야 한다.

    public Task SendChatAsync(ChatChannel channel, string target, string message)
        => SendAsync(new ChatRequest { Channel = (byte)channel, Target = target, Message = message }, PacketId.ChatRequest);

    public Task<ChatMessage> WaitForChatAsync(Func<ChatMessage, bool> match)
        => WaitForAsync(PacketId.ChatMessage, match);

    public Task SendPartyAsync(PartyCommand command, string target)
        => SendAsync(new PartyCommandRequest { Command = (byte)command, Target = target }, PacketId.PartyCommandRequest);

    public Task<PartyInviteNotice> WaitForPartyInviteAsync()
        => WaitForAsync<PartyInviteNotice>(PacketId.PartyInviteNotice, _ => true);

    public Task<PartyStateNotice> WaitForPartyStateAsync(Func<PartyStateNotice, bool> match)
        => WaitForAsync(PacketId.PartyStateNotice, match);

    public Task SendSocialAsync(SocialCommand command, string target)
        => SendAsync(new SocialCommandRequest { Command = (byte)command, Target = target }, PacketId.SocialCommandRequest);

    public Task<SocialStateResponse> WaitForSocialAsync(Func<SocialStateResponse, bool> match)
        => WaitForAsync(PacketId.SocialStateResponse, match);

    public Task SendQuestAsync(QuestCommand command, int questId, string commandId)
        => SendAsync(new QuestCommandRequest { Command = (byte)command, QuestId = questId, CommandId = commandId }, PacketId.QuestCommandRequest);

    public Task<QuestListResponse> WaitForQuestListAsync() => WaitForAsync<QuestListResponse>(PacketId.QuestListResponse, _ => true);
    public Task<QuestCommandResponse> WaitForQuestCommandAsync() => WaitForAsync<QuestCommandResponse>(PacketId.QuestCommandResponse, _ => true);

    public Task SendRankingAsync(RankingBoard board, bool snapshot)
        => SendAsync(new RankingRequest { Board = (byte)board, Snapshot = snapshot, Offset = 0, Count = 10 }, PacketId.RankingRequest);

    public Task<RankingResponse> WaitForRankingAsync() => WaitForAsync<RankingResponse>(PacketId.RankingResponse, _ => true);

    public async Task<ShopCommandResponse> ShopAsync(ShopCommand command, int itemCode, long characterItemId, int quantity)
    {
        var commandId = Guid.NewGuid().ToString("N");
        await SendAsync(new ShopCommandRequest
        {
            CommandId = commandId, Command = (byte)command, ItemCode = itemCode,
            CharacterItemId = characterItemId, Quantity = quantity,
        }, PacketId.ShopCommandRequest);
        return await WaitForAsync<ShopCommandResponse>(PacketId.ShopCommandResponse, response => response.CommandId == commandId);
    }

    public Task SendTradeAsync(TradeCommand command, string target, long characterItemId, long gold)
        => SendAsync(new TradeCommandRequest { Command = (byte)command, Target = target, CharacterItemId = characterItemId, Gold = gold }, PacketId.TradeCommandRequest);

    public Task<TradeStateNotice> WaitForTradeAsync(Func<TradeStateNotice, bool> match)
        => WaitForAsync(PacketId.TradeStateNotice, match);

    public async Task<T> WaitForAsync<T>(PacketId packetId, Func<T, bool> match) where T : PacketBase
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // 무엇이 대신 왔는지를 함께 남긴다. "안 왔다"만으로는 어디가 막혔는지 알 수 없다.
        var seen = new List<PacketId>();
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(_stream, timeout.Token);
                var received = (PacketId)PacketHeader.ReadId(packet);
                if (seen.Count < 40) seen.Add(received);
                if (received != packetId) continue;
                var message = MemoryPackSerializer.Deserialize<T>(packet);
                if (message is not null && match(message)) return message;
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Expected packet {packetId} did not arrive. Seen=[{string.Join(',', seen.Distinct())}]");
        }
    }

    public ValueTask DisposeAsync()
    {
        _stream.Dispose();
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task SendAsync<T>(T message, PacketId packetId) where T : PacketBase
    {
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _stream.WriteAsync(packet, timeout.Token);
    }

    private static async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactlyAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        if (size is < PacketHeader.Size or > PacketHeader.MaxFrameSize)
            throw new InvalidOperationException("Gateway returned an invalid frame length.");

        var packet = new byte[size];
        Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
        await ReadExactlyAsync(stream, packet.AsMemory(PacketHeader.Size), token);
        return packet;
    }

    private static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0) throw new IOException("Gateway closed the connection.");
            offset += read;
        }
    }
}
