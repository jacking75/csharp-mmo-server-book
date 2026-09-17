using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using MemoryPack;
using Microsoft.Data.Sqlite;
using SharedProtocol;
using SharedWorld;

var loginThumbprint = GetArgument(args, "--login-thumbprint", Environment.GetEnvironmentVariable("MMORPG_LOGIN_THUMBPRINT") ?? string.Empty);
var loginUrl = new Uri(GetArgument(args, "--login-url", loginThumbprint.Length > 0 ? "https://127.0.0.1:25211/" : "http://127.0.0.1:25211/"));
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
var skipOps = args.Contains("--skip-ops", StringComparer.Ordinal);
var bossOnly = args.Contains("--boss-only", StringComparer.Ordinal);
var logDatabasePath = GetArgument(args, "--log-db", string.Empty);
// Gateway 인증서 지문(P01). 주면 손교환을 하고 봉인된 연결로 붙는다 — 실제 클라이언트와 같은 경로다.
GatewayLink.ServerThumbprint = GetArgument(args, "--gateway-thumbprint", string.Empty);
// 대기열 순번 밀어 주기(P16)만 따로 본다. 정원이 1인 로그인 서버가 필요해 실행 방식이 다르다.
var queuePushCheck = args.Contains("--queue-push", StringComparer.Ordinal);
// Gateway 무중단 교체(P03). 스크립트가 이 파일을 보고 Gateway 를 내린다.
var handoverReadyFile = GetArgument(args, "--handover-ready-file", string.Empty);
// Gateway 가 "입장을 다른 Gateway 에게 넘겼다"고 알리는 값. 열거형은 Gateway 내부에 있으므로
// 여기서는 규약으로 값을 고정한다 — docs/network-protocol.md 참고.
const short GatewayHandoverResult = 1012;

using var http = PinnedHttpClient.Create(loginUrl, loginThumbprint, TimeSpan.FromSeconds(10));

if (!string.IsNullOrWhiteSpace(ticketToConsume))
{
    if (ticketAccountId <= 0)
        throw new InvalidOperationException("--account-id must be supplied with --ticket.");

    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, ticketAccountId, ticketToConsume, 2, 1);
    Console.WriteLine("World 2 prepared ticket entry and normal leave check passed.");
    return;
}

if (queuePushCheck)
{
    await VerifyQueuePositionPushAsync();
    return;
}

if (!string.IsNullOrWhiteSpace(handoverReadyFile))
{
    await VerifyGatewayHandoverAsync();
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
    classCode = (byte)(bossOnly ? CharacterClassCode.Warrior : CharacterClassCode.Archer),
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
    || ReadInt32(worldOneCharacter, "classCode") != createInfo.classCode)
    throw new InvalidOperationException("Character body type and class were not preserved by CharacterList.");

if (bossOnly)
{
    await BossPlaythrough.PrepareAsync(GetArgument(args, "--game-db", string.Empty), worldOneCharacterId, accountId, nickname);
    await BossPlaythrough.RunAsync(async () =>
    {
        var entered = await RequireSuccessAsync("Boss EnterField", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
        return await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(entered, "enterFieldToken"), 1, 1);
    });
    return;
}

if (args.Contains("--expansion-only", StringComparer.Ordinal))
{
    await VerifyExpansionOnlineAsync(worldOneCharacterId);
    return;
}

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
await VerifyLeaveAndImmediateReentryAsync(ticket);
var concurrentEnter = await RequireSuccessAsync("EnterField for concurrent ticket check", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
await VerifySingleTicketConsumptionAsync(gatewayHost, gatewayPort, secondaryGatewayPort, accountId, ReadString(concurrentEnter, "enterFieldToken"));
var worldTwoEnter = await RequireSuccessAsync("EnterField world 2", await PostAsync("EnterField", new { accountId, authToken, worldId = 2, nickName = $"W{suffix}" }));
await VerifyGatewayEntryAndLeaveAsync(gatewayHost, 25217, accountId, ReadString(worldTwoEnter, "enterFieldToken"), 2, 1);
await VerifyMultiGatewaySnapshotsAndNpcAsync(worldOneCharacterId);
await VerifyContentFeaturesAsync(worldOneCharacterId);
// 채널 검사도 포털 전이보다 먼저 한다. 캐릭터가 맵 1(보통 맵)에 있어야 "고른 채널로 들어간다"를 볼 수 있다 —
// 맵 2는 인스턴스 맵이라 채널을 사람이 고르지 않고 서버가 배정한다(X01).
await VerifyChannelSelectionAsync();
await VerifyInGameChannelChangeAsync();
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
/// 내려가는 Gateway 가 입장을 다른 Gateway 에게 넘긴다(P03).
///
/// 예전에는 Gateway 를 내리면 그 프로세스에 붙어 있던 세션이 전부 끊기고, 캐릭터도 월드에서 나갔다.
/// 여기서 보는 것은 <b>캐릭터가 월드에 그대로 있는가</b>이다 — 다른 Gateway 로 재개 토큰을 들고 붙었을 때
/// 로그인도 재입장도 없이 같은 캐릭터가 같은 맵에서 이어지면 성공이다.
///
/// Gateway 를 내리는 것은 바깥 스크립트가 한다(tools/local/Invoke-GatewayHandoverCheck.ps1).
/// 준비가 끝났다는 신호를 파일로 남기고, 그 뒤에 오는 종료 통지를 기다린다.
/// </summary>
async Task VerifyGatewayHandoverAsync()
{
    var (handoverAccount, handoverToken, handoverNick) = await CreateQueueAccountAsync("h");
    var enter = await RequireSuccessAsync("EnterField for handover check",
        await PostAsync("EnterField", new { accountId = handoverAccount, authToken = handoverToken, worldId = 1, nickName = handoverNick }));
    var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, handoverAccount, ReadString(enter, "enterFieldToken"), 1, 1);
    var resumeToken = session.Entry.ResumeToken;
    var characterId = session.Entry.CharacterId;
    if (string.IsNullOrWhiteSpace(resumeToken)) throw new InvalidOperationException("Field entry did not issue a resume token.");
    await session.WaitForSnapshotAsync([characterId], requireNpc: false);

    // 여기서부터 바깥 스크립트가 Gateway 를 내린다.
    await File.WriteAllTextAsync(handoverReadyFile, JsonSerializer.Serialize(new { accountId = handoverAccount, characterId }));
    var closeResult = await session.WaitForForceCloseAsync();
    if (closeResult != GatewayHandoverResult)
        throw new InvalidOperationException($"The Gateway closed with result {closeResult} instead of announcing a handover.");
    await session.DisposeAsync();

    // 다른 Gateway 로 붙는다. 로그인도 새 티켓도 없이 재개 토큰 하나로 이어져야 한다.
    await using var moved = await ResumeGatewayEntryAsync(gatewayHost, secondaryGatewayPort, handoverAccount, resumeToken, characterId);
    var vision = await moved.WaitForSnapshotAsync([characterId], requireNpc: false);
    if (vision.MapId != 1) throw new InvalidOperationException($"The handed-over session landed on map {vision.MapId}.");
    await moved.LeaveAsync();
    Console.WriteLine("Gateway handover check passed: the character stayed in the world across a Gateway restart.");
}

/// <summary>
/// 게임 안에서 채널을 바꾼다(P14).
///
/// 재입장이 아니라 <b>서 있던 자리 그대로</b> 옮겨져야 한다. 그래서 보는 것이 셋이다 —
/// 결과가 성공인가, 뒤이어 온 MapChanged 의 채널이 바뀌었는가, 맵과 자리는 그대로인가.
/// 없는 채널을 고르면 거절이 돌아오고 그 자리에 그대로 남아 있어야 한다.
/// </summary>
async Task VerifyInGameChannelChangeAsync()
{
    var openChannels = worlds.GetProperty("worldList").EnumerateArray()
        .First(world => ReadInt32(world, "id") == 1)
        .GetProperty("channels").EnumerateArray().Select(channel => channel.GetInt32()).ToArray();
    if (openChannels.Length < 2)
        throw new InvalidOperationException("The in-game channel change check needs at least two open channels.");

    var from = openChannels[0];
    var to = openChannels[1];
    var channelEnter = await RequireSuccessAsync("EnterField for channel change",
        await PostAsync("EnterField", new { accountId, authToken, worldId = 1, channelId = from, nickName = nickname }));
    await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(channelEnter, "enterFieldToken"), 1, 1);

    // 없는 채널부터 시도한다. 거절당한 뒤에도 그 자리에 남아 있어야 다음 요청이 통한다.
    var refused = await session.ChangeChannelAsync(openChannels.Max() + 7);
    if (refused.Result == 0)
        throw new InvalidOperationException("The Gateway accepted a channel that no Field is serving.");

    var changed = await session.ChangeChannelAsync(to);
    if (changed.Result != 0 || changed.ChannelId != to)
        throw new InvalidOperationException($"In-game channel change failed. Result={changed.Result} Channel={changed.ChannelId}.");
    var moved = await session.WaitForChannelChangedAsync(to);
    if (moved.MapId != 1)
        throw new InvalidOperationException($"Channel change moved the character to map {moved.MapId}.");

    await session.LeaveAsync();
    Console.WriteLine($"In-game channel change check passed ({from} -> {to}).");
}

/// <summary>
/// 줄에 선 사람에게 순번을 서버가 밀어 준다(P16).
///
/// 정원이 1인 로그인 서버에 두 계정을 붙인다. 앞사람이 들어가 있는 동안 뒷사람은 스트림을 열어 두고
/// <b>다시 묻지 않는다</b>. 앞사람이 나가면 그 스트림으로 입장 티켓이 그대로 내려온다.
/// </summary>
async Task VerifyQueuePositionPushAsync()
{
    var (firstAccount, firstToken, firstNick) = await CreateQueueAccountAsync("a");
    var (secondAccount, secondToken, secondNick) = await CreateQueueAccountAsync("b");

    // 앞사람이 정원 하나를 차지한다. 실제로 Field 까지 들어가야 접속 집합에 남는다.
    // 앞사람도 같은 스트림으로 들어간다 — 앞선 검사가 남긴 접속이 아직 안 빠졌으면 여기서도 줄을 설 수 있다.
    var firstEnter = await ReadQueueStreamAsync(firstAccount, firstToken, firstNick, []);
    if (ReadInt32(firstEnter, "result") != 0)
        throw new InvalidOperationException($"The queue holder could not enter. Result={ReadInt32(firstEnter, "result")}.");
    await using var holder = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, firstAccount, ReadString(firstEnter, "enterFieldToken"), 1, 1);

    // 뒷사람은 스트림 하나만 열고 기다린다. 순번은 서버가 밀어 준다.
    var positions = new List<int>();
    var admitted = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
    var stream = Task.Run(async () =>
    {
        try { admitted.TrySetResult(await ReadQueueStreamAsync(secondAccount, secondToken, secondNick, positions)); }
        catch (Exception exception) { admitted.TrySetException(exception); }
    });

    // 순번이 밀려 올 때까지 기다린다. 클라이언트는 이 동안 아무것도 보내지 않는다.
    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (positions.Count == 0 && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
    if (positions.Count == 0) throw new InvalidOperationException("The server did not push a queue position.");
    if (positions[0] < 1) throw new InvalidOperationException($"The pushed queue position was {positions[0]}.");

    // 같은 계정은 한 스트림만 가질 수 있다. 두 번째 연결은 입장 대기 대신 명시적인 오류 한 줄로 끝난다(R10).
    var duplicate = await ReadQueueStreamAsync(secondAccount, secondToken, secondNick, []);
    if (ReadInt32(duplicate, "result") != LoginApiErrorCode.QueueStreamBusy)
        throw new InvalidOperationException("A duplicate queue stream was not rejected for the same account.");

    // 한 IP는 세 스트림까지만 열 수 있다. 이미 열린 second 스트림에 서로 다른 두 계정을 더해 셋을 만들고,
    // 네 번째는 HTTP 429로 즉시 거절되는지 확인한다.
    var (thirdAccount, thirdToken, thirdNick) = await CreateQueueAccountAsync("c");
    var (fourthAccount, fourthToken, fourthNick) = await CreateQueueAccountAsync("d");
    var (fifthAccount, fifthToken, fifthNick) = await CreateQueueAccountAsync("e");
    using var extraStreamsCancellation = new CancellationTokenSource();
    var thirdPositions = new List<int>();
    var fourthPositions = new List<int>();
    var thirdStream = Task.Run(() => ReadQueueStreamAsync(thirdAccount, thirdToken, thirdNick, thirdPositions, extraStreamsCancellation.Token));
    var fourthStream = Task.Run(() => ReadQueueStreamAsync(fourthAccount, fourthToken, fourthNick, fourthPositions, extraStreamsCancellation.Token));
    var streamLimitDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while ((thirdPositions.Count == 0 || fourthPositions.Count == 0) && DateTimeOffset.UtcNow < streamLimitDeadline) await Task.Delay(100);
    if (thirdPositions.Count == 0 || fourthPositions.Count == 0)
        throw new InvalidOperationException("The additional queue streams did not stay open.");
    using (var fourthRequest = QueueRequest(fifthAccount, fifthToken, fifthNick))
    using (var fourthResponse = await http.SendAsync(fourthRequest, HttpCompletionOption.ResponseHeadersRead))
    {
        if ((int)fourthResponse.StatusCode != 429)
            throw new InvalidOperationException($"The fourth queue stream returned {(int)fourthResponse.StatusCode} instead of 429.");
    }
    extraStreamsCancellation.Cancel();
    try { await Task.WhenAll(thirdStream, fourthStream); }
    catch (OperationCanceledException) { }

    // 앞사람이 나가면 자리가 비고, 열려 있던 스트림으로 입장 티켓이 내려온다.
    await holder.LeaveAsync();
    var result = await admitted.Task.WaitAsync(TimeSpan.FromSeconds(30));
    await stream;
    if (ReadInt32(result, "result") != 0 || string.IsNullOrWhiteSpace(ReadString(result, "enterFieldToken")))
        throw new InvalidOperationException($"The queue stream did not deliver a ticket. Result={ReadInt32(result, "result")}.");

    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, secondAccount, ReadString(result, "enterFieldToken"));
    Console.WriteLine($"Queue position push check passed (pushed positions: {string.Join(", ", positions)}).");
}

/// <summary>대기열 스트림을 끝까지 읽는다. 순번은 모아 두고, 입장 응답이 오면 그것을 돌려준다(P16).</summary>
async Task<JsonElement> ReadQueueStreamAsync(long queueAccountId, string queueAuthToken, string queueNickname, List<int> positions,
    CancellationToken token = default)
{
    using var request = QueueRequest(queueAccountId, queueAuthToken, queueNickname);
    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    response.EnsureSuccessStatusCode();
    if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        throw new InvalidOperationException("The queue endpoint did not answer with a server-sent event stream.");

    using var body = await response.Content.ReadAsStreamAsync();
    using var reader = new StreamReader(body);
    while (await reader.ReadLineAsync(token) is { } line)
    {
        if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
        using var document = JsonDocument.Parse(line["data: ".Length..]);
        var payload = document.RootElement.Clone();
        if (ReadInt32(payload, "result") == LoginApiErrorCode.LoginQueued) { positions.Add(ReadInt32(payload, "queuePosition")); continue; }
        return payload;
    }

    throw new InvalidOperationException("The queue stream closed before a decision arrived.");
}

static HttpRequestMessage QueueRequest(long queueAccountId, string queueAuthToken, string queueNickname)
    => new(HttpMethod.Post, "EnterFieldQueue")
    {
        Content = JsonContent.Create(new { accountId = queueAccountId, authToken = queueAuthToken, worldId = 1, nickName = queueNickname }),
    };

async Task<(long AccountId, string AuthToken, string Nickname)> CreateQueueAccountAsync(string tag)
{
    var queueEmail = $"q{tag}{suffix}@example.com";
    var queueNickname = $"Q{tag}{suffix}";
    await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email = queueEmail, password }));
    var queueLogin = await RequireSuccessAsync("Login", await PostAsync("Login", new { email = queueEmail, password, clientVersion = ClientBuild.Version }));
    var queueAccountId = ReadInt64(queueLogin, "accountId");
    var queueAuthToken = ReadString(queueLogin, "authToken");
    var queueDefaults = await RequireSuccessAsync("CharacterCreationDefaults", await PostAsync("CharacterCreationDefaults", new { accountId = queueAccountId, authToken = queueAuthToken }));
    var queueLook = queueDefaults.GetProperty("defaults");
    await RequireSuccessAsync("CreateCharacter", await PostAsync("CreateCharacter", new
    {
        accountId = queueAccountId,
        authToken = queueAuthToken,
        worldId = 1,
        createCharacterInfo = new
        {
            nickname = queueNickname,
            bodyType = (byte)CharacterBodyType.Female,
            classCode = (byte)CharacterClassCode.Archer,
            eye = ReadInt32(queueLook, "eye"),
            hairStyle = ReadInt32(queueLook, "hairStyle"),
            mustache = ReadInt32(queueLook, "mustache"),
            cloak = ReadInt32(queueLook, "cloak"),
            pants = ReadInt32(queueLook, "pants"),
            dress = ReadInt32(queueLook, "dress"),
            armor = ReadInt32(queueLook, "armor"),
            helmet = ReadInt32(queueLook, "helmet"),
        },
    }));
    return (queueAccountId, queueAuthToken, queueNickname);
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
    await VerifyAccountBoundaryAsync(secondAccountId, secondAuthToken, secondNickname);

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
async Task VerifyExpansionOnlineAsync(long characterId)
{
    var entered = await RequireSuccessAsync("Expansion EnterField", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using (var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(entered, "enterFieldToken"), 1, 1))
    {
        await session.VisitServiceAsync(102);
        var catalog = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.List, ServiceId = 102, Quantity = 1,
        });
        if (catalog.Result != 0 || catalog.Entries.Count(item => item.CanBuy) != TownService.Find(102)!.Stock.Length
            || catalog.Entries.Single(item => item.Code == 2104).Price != 180
            || !catalog.Entries.Any(item => item.Code == 2515 && item.CanBuy && item.Price == 950))
            throw new InvalidOperationException($"Expansion shop catalog failed: {catalog.Result}.");
        var blocked = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ServiceId = 102, ItemCode = 2507, Quantity = 1,
        });
        if (blocked.Result != (short)EconomyResult.NotTradable) throw new InvalidOperationException("Drop-only gear was purchasable online.");
        var questId = Guid.NewGuid().ToString("N");
        await session.SendQuestAsync(QuestCommand.Accept, 1, questId);
        if ((await session.WaitForQuestCommandAsync()).Result != 0) throw new InvalidOperationException("Online quest accept failed.");
        await session.SendQuestAsync(QuestCommand.Accept, 1, questId);
        if ((await session.WaitForQuestCommandAsync()).Result != 0) throw new InvalidOperationException("Online quest receipt replay failed.");
        await session.MoveToPointAsync(1504, 864);
        await session.CrossPortalAsync(1, 0, 3);
        Console.WriteLine("Expansion village -> frostmarsh portal passed.");
        await session.MoveToPointAsync(2528, 1824);
        await session.CrossPortalAsync(1, 0, 4);
        Console.WriteLine("Expansion frostmarsh -> cave portal passed.");
        await session.MoveToPointAsync(736, 1184);
        await session.MoveToPointAsync(1984, 1248);
        if (!session.SeenNpcTypes.Contains(4) || !session.SeenNpcTypes.Contains(7))
            throw new InvalidOperationException("Golem/ogre boss spawns did not enter AOI.");
        var remote = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.List, ServiceId = 102, Quantity = 1,
        });
        if (remote.Result != (short)EconomyResult.InvalidRequest) throw new InvalidOperationException("Remote town service was accepted.");
        await session.LeaveAsync();
    }
    var reentry = await RequireSuccessAsync("Expansion reentry", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using var restored = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(reentry, "enterFieldToken"), 1, 4);
    await restored.LeaveAsync();
    Console.WriteLine("Expansion online: shop catalog/stock, quest replay, both portals, both boss AOI, range rejection and cave reentry passed.");
}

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
    var opsKey = Environment.GetEnvironmentVariable("MMORPG_OPS_KEY") ?? Environment.GetEnvironmentVariable("MMORPG_INTERNAL_KEY");
    var opsInternalKey = Environment.GetEnvironmentVariable("MMORPG_OPS_INTERNAL_KEY");
    if (!skipOps && (string.IsNullOrWhiteSpace(opsKey) || string.IsNullOrWhiteSpace(opsInternalKey)))
        throw new InvalidOperationException("Ops checks require MMORPG_OPS_KEY and MMORPG_OPS_INTERNAL_KEY. Use --skip-ops only for an intentional partial run.");
    if (!skipOps)
    {
        await SendMailAsync(opsInternalKey!, secondCharacterId);
        // 전투 검사는 NPC 순찰 타이밍에 흔들리지 않도록 두 캐릭터를 목표 순찰로 가까이에 둔 뒤 입장한다.
        await PositionCharacterAsync(opsInternalKey!, firstCharacterId, 1600, 1248);
        await PositionCharacterAsync(opsInternalKey!, secondCharacterId, 1600, 1184);
    }

    var firstEnter = await RequireSuccessAsync("EnterField content-check first", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    var secondEnter = await RequireSuccessAsync("EnterField content-check second", await PostAsync("EnterField", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, nickName = secondNickname }));
    await using var first = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(firstEnter, "enterFieldToken"), 1, 1);
    await using var second = await OpenGatewayEntryAsync(gatewayHost, secondaryGatewayPort, secondAccountId, ReadString(secondEnter, "enterFieldToken"), 1, 1);
    await Task.WhenAll(first.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false),
        second.WaitForSnapshotAsync([firstCharacterId, secondCharacterId], requireNpc: false));

    if (!skipOps)
    {
        var mails = await second.RequestMailAsync();
        var offlineMail = mails.Single(mail => mail.Title.StartsWith("e2e-offline-", StringComparison.Ordinal));
        var claimId = Guid.NewGuid().ToString("N");
        var claimed = await second.ClaimMailAsync(offlineMail.MailId, claimId);
        var replayed = await second.ClaimMailAsync(offlineMail.MailId, Guid.NewGuid().ToString("N"));
        if (claimed.Result != 0 || replayed.Result != (short)EconomyResult.AlreadyClaimed)
            throw new InvalidOperationException($"Offline mail claim contract failed: {claimed.Result}/{replayed.Result}.");
    }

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
    if (firstQuest.TargetId == 1)
    {
        for (var kill = 0; kill < firstQuest.TargetCount; kill++)
        {
            if (kill > 0) await Task.Delay(TimeSpan.FromMilliseconds(5500));
            var killed = await first.KillNpcAsync(107);
            if (killed.KillerCharacterId != firstCharacterId)
                throw new InvalidOperationException("Quest target was killed by an unexpected character.");
        }
        await first.SendQuestAsync(QuestCommand.List, 0, string.Empty);
        var progressed = await first.WaitForQuestListAsync();
        var questProgress = progressed.Quests.Single(progress => progress.QuestId == firstQuest.QuestId);
        if (questProgress.Progress < firstQuest.TargetCount || questProgress.Status != (int)QuestStatus.Completable)
            throw new InvalidOperationException("NPC kills did not make the accepted quest completable.");
        var rewardQuantityBefore = (await first.RequestEquipmentAsync()).Items
            .Where(item => item.Code == firstQuest.RewardItemCode).Sum(item => item.Quantity);
        await first.SendQuestAsync(QuestCommand.Complete, firstQuest.QuestId, Guid.NewGuid().ToString("N"));
        var completed = await first.WaitForQuestCommandAsync();
        if (completed.Result != 0 || completed.Status != (int)QuestStatus.Rewarded)
            throw new InvalidOperationException("Quest completion did not persist its reward.");
        if (firstQuest.RewardItemCode > 0)
        {
            var rewardQuantityAfter = (await first.RequestEquipmentAsync()).Items
                .Where(item => item.Code == firstQuest.RewardItemCode).Sum(item => item.Quantity);
            if (rewardQuantityAfter <= rewardQuantityBefore)
                throw new InvalidOperationException("Quest reward item was not added to inventory.");
        }
    }

    // ---- 랭킹(C06) ----
    await first.SendRankingAsync(RankingBoard.Level, snapshot: false);
    var ranking = await first.WaitForRankingAsync();
    if (ranking.Result != 0) throw new InvalidOperationException($"Ranking query failed with result {ranking.Result}.");

    // ---- 상점·거래(C04) ----
    // 값이 오가는 것을 보려면 팔 물건이 있어야 한다. 운영 API(O05)로 재료 아이템을 지급해 그것을 쓴다.
    // 운영 키가 없는 환경에서는 이 구간만 건너뛴다.
    if (!skipOps)
    {
        await GrantItemAsync(opsKey!, firstCharacterId, 3001, 2);
        // 지급은 DB를 직접 바꾸므로 Field가 들고 있던 사본을 다시 읽어야 한다(O05).
        // 그 갱신이 인벤토리 응답으로 되돌아오는 것까지가 이 검증이다.
        var refreshed = await first.WaitForAsync<EquipmentInventoryResponse>(PacketId.EquipmentInventoryResponse,
            response => response.State is not null && response.State.Items.Any(item => item.Code == 3001));
        var granted = refreshed.State!.Items.Where(item => item.Code == 3001).ToArray();
        await VerifyOpsToolsAsync(opsKey!, first, firstCharacterId);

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

        if (string.IsNullOrWhiteSpace(logDatabasePath))
            throw new InvalidOperationException("Ops restore success check requires --log-db.");
        var discardItem = senderInventory.Items.First(item => item.Code == 3001);
        var quantityBeforeLoss = senderInventory.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity);
        var discarded = await first.DiscardItemAsync(discardItem.CharacterItemId);
        if (discarded.Result != 0) throw new InvalidOperationException($"Item loss setup failed with result {discarded.Result}.");
        var eventId = await WaitForItemLossEventAsync(logDatabasePath, firstCharacterId, 3001);
        await RestoreAndRequireSuccessAsync(opsKey!, firstCharacterId, eventId);
        await RestoreAndRequireSuccessAsync(opsKey!, firstCharacterId, eventId);
        var restoredInventory = await first.WaitForAsync<EquipmentInventoryResponse>(PacketId.EquipmentInventoryResponse,
            response => response.State.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity) == quantityBeforeLoss);
        await Task.Delay(250);
        var afterReplay = await first.RequestEquipmentAsync();
        if (afterReplay.Items.Where(item => item.Code == 3001).Sum(item => item.Quantity) != quantityBeforeLoss)
            throw new InvalidOperationException("Replaying one loss event restored the item more than once.");

        var receiverItem = (await second.RequestEquipmentAsync()).Items.First(item => item.CharacterItemId == tradable.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Request, nickname, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerName == secondNickname);
        await first.SendTradeAsync(TradeCommand.Accept, string.Empty, 0, 0);
        await second.WaitForTradeAsync(state => state.Accepted);
        await second.SendTradeAsync(TradeCommand.Offer, string.Empty, receiverItem.CharacterItemId, 0);
        await first.WaitForTradeAsync(state => state.PartnerItemId == receiverItem.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerConfirmed);
        var secondResumeToken = second.Entry.ResumeToken;
        second.AbortConnection();
        await Task.Delay(500);
        await using var resumedSecond = await ResumeGatewayEntryAsync(gatewayHost, secondaryGatewayPort,
            secondAccountId, secondResumeToken, secondCharacterId);
        var inventoryAfterCancel = await resumedSecond.RequestEquipmentAsync();
        if (inventoryAfterCancel.Items.All(item => item.CharacterItemId != receiverItem.CharacterItemId))
            throw new InvalidOperationException("Trade disconnect moved or lost the offered item.");
        await resumedSecond.LeaveAsync();
        var cancelled = await first.WaitForTradeAsync(state => state.Closed);
        if (cancelled.Result != (short)EconomyResult.Unavailable)
            throw new InvalidOperationException($"Trade disconnect was not cancelled when the resumed player left: {cancelled.Result}.");
        await first.LeaveAsync();
    }

    await Task.WhenAll(first.LeaveAsync(), second.LeaveAsync());
    if (!skipOps)
    {
        using var transfer = await SendOpsAsync(opsKey!, HttpMethod.Post, "ops/character/transfer", new
        {
            worldId = 1, characterId = secondCharacterId, targetAccountId = accountId,
            requestId = Guid.NewGuid().ToString("N"), reason = "e2e offline transfer",
        });
        transfer.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await transfer.Content.ReadAsStringAsync());
        if (ReadInt32(body.RootElement, "result") != 0)
            throw new InvalidOperationException("Offline character transfer did not succeed.");
        var transferred = await RequireSuccessAsync("CharacterList after offline transfer",
            await PostAsync("CharacterList", new { accountId, authToken, worldId = 1 }));
        if (!ContainsNickname(transferred, secondNickname))
            throw new InvalidOperationException("Transferred character did not appear in the target account.");
    }
    Console.WriteLine("Chat, party, friend/guild, shop, trade, quest, and ranking checks passed.");
}

async Task<long> WaitForItemLossEventAsync(string databasePath, long characterId, int itemCode)
{
    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
    while (DateTimeOffset.UtcNow < deadline)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventId FROM GameEvent WHERE EventType=@type AND CharacterId=@character AND IntA=@item ORDER BY EventId DESC LIMIT 1";
        command.Parameters.AddWithValue("@type", GameEventType.ItemLoss);
        command.Parameters.AddWithValue("@character", characterId);
        command.Parameters.AddWithValue("@item", itemCode);
        var value = await command.ExecuteScalarAsync();
        if (value is not null) return Convert.ToInt64(value);
        await Task.Delay(100);
    }
    throw new InvalidOperationException("The discarded item did not reach the game log.");
}

async Task RestoreAndRequireSuccessAsync(string opsKey, long characterId, long eventId)
{
    using var response = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/item/restore", new
    {
        worldId = 1, characterId, eventId, requestId = Guid.NewGuid().ToString("N"), reason = "e2e restore",
    });
    response.EnsureSuccessStatusCode();
    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    if (ReadInt32(body.RootElement, "result") != 0)
        throw new InvalidOperationException("Item restore with a matching loss event failed.");
}

async Task VerifyAccountBoundaryAsync(long otherAccountId, string otherAuthToken, string otherNickname)
{
    var bodies = new[]
    {
        ("CharacterList", $"{{\"accountId\":{accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\",\"worldId\":1}}"),
        ("DeleteCharacter", $"{{\"accountId\":{accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\",\"worldId\":1,\"nickName\":\"{otherNickname}\"}}"),
        ("EnterField", $"{{\"accountId\":{accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\",\"worldId\":1,\"nickName\":\"{otherNickname}\"}}"),
    };
    foreach (var (path, json) in bodies)
    {
        using var response = await http.PostAsync(path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        if (response.IsSuccessStatusCode)
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (ReadInt32(document.RootElement, "result") == 0)
                throw new InvalidOperationException($"Duplicate account boundary bypassed {path}.");
        }
    }
}

async Task SendMailAsync(string internalKey, long characterId)
{
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:25213/"), Timeout = TimeSpan.FromSeconds(10) };
    using var request = new HttpRequestMessage(HttpMethod.Post, "internal/mail/send")
    {
        Content = JsonContent.Create(new MailSendRequestData
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), SenderName = "e2e",
            Title = $"e2e-offline-{Guid.NewGuid():N}", Body = "offline delivery", Gold = 3, ExpiresInDays = 1,
        }),
    };
    request.Headers.Add(InternalSecurity.CallerHeader, InternalSecurity.OperatorRole);
    request.Headers.Add(InternalSecurity.KeyHeader, internalKey);
    using var response = await client.SendAsync(request);
    response.EnsureSuccessStatusCode();
    var result = await response.Content.ReadFromJsonAsync<CharacterServiceResponse<object>>();
    if (result?.Result != 0) throw new InvalidOperationException($"Offline mail send failed with result {result?.Result}.");
}

async Task PositionCharacterAsync(string internalKey, long characterId, float x, float y)
{
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:25213/"), Timeout = TimeSpan.FromSeconds(10) };
    var owner = $"e2e-position:{Guid.NewGuid():N}";

    async Task<CharacterServiceResponse<T>> PostInternalAsync<T>(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(InternalSecurity.CallerHeader, InternalSecurity.OperatorRole);
        request.Headers.Add(InternalSecurity.KeyHeader, internalKey);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>()
            ?? throw new InvalidOperationException($"Invalid DBWorker response from {path}.");
    }

    var acquired = await PostInternalAsync<RuntimeData>("internal/runtime/acquire", new RuntimeAcquireRequest
    {
        WorldId = 1, CharacterId = characterId, OwnerId = owner, RequestId = Guid.NewGuid().ToString("N"),
    });
    if (acquired.Result != 0 || acquired.Data is null)
        throw new InvalidOperationException($"Character positioning acquire failed with result {acquired.Result}.");

    var runtime = acquired.Data;
    try
    {
        var saved = await PostInternalAsync<RuntimeData>("internal/runtime/save", new RuntimeSaveRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = owner, OwnerEpoch = runtime.OwnerEpoch,
            ExpectedVersion = runtime.StateVersion, RequestId = Guid.NewGuid().ToString("N"), MapId = 1,
            PositionX = x, PositionY = y, Hp = runtime.Hp, DeadAtUnixMs = runtime.DeadAtUnixMs,
        });
        if (saved.Result != 0)
            throw new InvalidOperationException($"Character positioning save failed with result {saved.Result}.");
    }
    finally
    {
        var released = await PostInternalAsync<object>("internal/runtime/release", new RuntimeLeaseRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = owner, OwnerEpoch = runtime.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N"),
        });
        if (released.Result != 0)
            throw new InvalidOperationException($"Character positioning release failed with result {released.Result}.");
    }
}

/// <summary>운영 API로 아이템을 지급한다(O05). 거래·상점 검증이 쓸 물건을 만드는 용도다.</summary>
/// <summary>
/// 운영 도구가 넓어진 부분을 확인한다(P10·P11·P12).
///
/// 세 가지를 본다.
///   * 증설·축소 판단이 실제로 나오는가(P10) — 값이 아니라 "판단하는 쪽이 있는가"가 요점이다.
///   * 치팅 검토 목록을 읽을 수 있는가(P11). 봇이 매크로로 판정되지 않을 수 있으므로 비어 있어도 통과다.
///   * 아이템 복구가 <b>근거 없이는 거절하는가</b>(P12), 그리고 접속 중인 캐릭터의 계정 이관을 막는가.
///
/// 마지막 둘이 이 검증의 핵심이다. 운영 도구에서 위험한 것은 "안 되는 것"이 되는 순간이다.
/// </summary>
async Task VerifyOpsToolsAsync(string opsKey, GatewaySession session, long characterId)
{
    var maintenanceEmail = $"m-{Guid.NewGuid():N}@e.co";
    await RequireSuccessAsync("Create maintenance-check account", await PostAsync("CreateAccount", new { email = maintenanceEmail, password }));
    using var scaling = await SendOpsAsync(opsKey, HttpMethod.Get, "ops/scaling", body: null);
    scaling.EnsureSuccessStatusCode();
    using var scalingBody = JsonDocument.Parse(await scaling.Content.ReadAsStringAsync());
    if (!scalingBody.RootElement.TryGetProperty("worlds", out _))
        throw new InvalidOperationException("The scaling endpoint did not return a decision list.");

    using var anomalies = await SendOpsAsync(opsKey, HttpMethod.Get, "ops/anomaly?status=pending", body: null);
    anomalies.EnsureSuccessStatusCode();
    using var anomalyBody = JsonDocument.Parse(await anomalies.Content.ReadAsStringAsync());
    if (!anomalyBody.RootElement.TryGetProperty("reports", out _))
        throw new InvalidOperationException("The anomaly endpoint did not return a review list.");

    // 근거(게임 로그의 "잃음" 한 줄)가 없는 복구는 거절돼야 한다. 이것이 없으면 복구 경로가 곧 복사 경로다.
    using var restore = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/item/restore", new
    {
        worldId = 1, characterId, eventId = 999_999_999L, requestId = Guid.NewGuid().ToString("N"), reason = "e2e",
    });
    restore.EnsureSuccessStatusCode();
    using var restoreBody = JsonDocument.Parse(await restore.Content.ReadAsStringAsync());
    if (ReadInt32(restoreBody.RootElement, "result") == 0)
        throw new InvalidOperationException("Item restore accepted an event id with no matching loss record.");

    // 접속 중인 캐릭터는 옮길 수 없다. 옮기면 Field 가 들고 있는 사본이 옛 계정으로 저장된다.
    using var transfer = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/character/transfer", new
    {
        worldId = 1, characterId, targetAccountId = 999_999L, requestId = Guid.NewGuid().ToString("N"), reason = "e2e",
    });
    transfer.EnsureSuccessStatusCode();
    using var transferBody = JsonDocument.Parse(await transfer.Content.ReadAsStringAsync());
    if (ReadInt32(transferBody.RootElement, "result") == 0)
        throw new InvalidOperationException("Character transfer accepted a character that is online.");

    var noticeText = $"e2e-notice-{Guid.NewGuid():N}";
    using (var notice = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/notice", new { worldId = 1, message = noticeText }))
        notice.EnsureSuccessStatusCode();
    var receivedNotice = await session.WaitForAsync<ServerNotice>(PacketId.ServerNotice, message => message.Message == noticeText);
    if (receivedNotice.Message != noticeText) throw new InvalidOperationException("Ops notice was not delivered.");

    using (var maintenance = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/maintenance",
               new { enabled = true, message = "e2e maintenance", allowedAccountIds = Array.Empty<long>(), reason = "e2e" }))
        maintenance.EnsureSuccessStatusCode();
    var blockedLogin = await PostAsync("Login", new { email = maintenanceEmail, password, clientVersion = ClientBuild.Version });
    if (ReadInt32(blockedLogin, "result") == 0) throw new InvalidOperationException("Maintenance accepted a normal login.");
    using (var maintenance = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/maintenance",
               new { enabled = false, message = string.Empty, allowedAccountIds = Array.Empty<long>(), reason = "e2e" }))
        maintenance.EnsureSuccessStatusCode();

    var maintenanceLogin = await RequireSuccessAsync("Login after maintenance", await PostAsync("Login",
        new { email = maintenanceEmail, password, clientVersion = ClientBuild.Version }));
    var sanctionAccountId = ReadInt64(maintenanceLogin, "accountId");
    using (var ban = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/ban",
               new { accountId = sanctionAccountId, minutes = 1, reason = "e2e" }))
        ban.EnsureSuccessStatusCode();
    var bannedLogin = await PostAsync("Login", new { email = maintenanceEmail, password, clientVersion = ClientBuild.Version });
    if (ReadInt32(bannedLogin, "result") == 0) throw new InvalidOperationException("Banned account was able to log in.");
    using (var unban = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/unban",
               new { accountId = sanctionAccountId, reason = "e2e cleanup" }))
        unban.EnsureSuccessStatusCode();

    Console.WriteLine("Ops tool checks passed (scaling decisions, anomaly review list, item restore guard, transfer guard).");
}

async Task<HttpResponseMessage> SendOpsAsync(string opsKey, HttpMethod method, string path, object? body)
{
    var request = new HttpRequestMessage(method, path);
    if (body is not null) request.Content = JsonContent.Create(body);
    request.Headers.Add("X-Ops-Key", opsKey);
    request.Headers.Add("X-Ops-Actor", "e2e");
    return await http.SendAsync(request);
}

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

/// <summary>
/// 퇴장 응답 뒤 기다리지 않고 같은 캐릭터를 다시 입장시킨다. writer lease가 실패 경로에 남으면 여기서 Busy가 된다(R03·V02).
/// </summary>
async Task VerifyLeaveAndImmediateReentryAsync(string ticket)
{
    await using (var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ticket, 1, 1))
        await session.LeaveAsync();

    var reenter = await RequireSuccessAsync("EnterField immediately after leave",
        await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await VerifyGatewayEntryAndLeaveAsync(gatewayHost, gatewayPort, accountId, ReadString(reenter, "enterFieldToken"));

    // 저장 주기(5초) 바로 앞까지 입력을 보내 퇴장과 주기 저장이 겹치는 경로를 다섯 번 확인한다.
    // 이동하지 않는 입력이라 포털 전이 없이 저장 타이밍만 재현한다(V02).
    for (var attempt = 1; attempt <= 5; attempt++)
    {
        var overlap = await RequireSuccessAsync($"EnterField for periodic-save leave {attempt}",
            await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
        await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(overlap, "enterFieldToken"), 1, 1);
        await session.MoveForAsync(0, 0, 0, TimeSpan.FromMilliseconds(4900));
        await session.LeaveAsync();
    }
}

static async Task VerifySingleTicketConsumptionAsync(string host, int firstPort, int secondPort, long accountId, string ticket)
{
    using var first = new TcpClient();
    using var second = new TcpClient();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await first.ConnectAsync(host, firstPort, timeout.Token);
    await second.ConnectAsync(host, secondPort, timeout.Token);
    await using var firstLink = await GatewayLink.OpenAsync(first, timeout.Token);
    await using var secondLink = await GatewayLink.OpenAsync(second, timeout.Token);

    var packet = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
    PacketHeader.Write(packet, PacketId.LoginRequest);
    await Task.WhenAll(firstLink.SendAsync(packet, timeout.Token), secondLink.SendAsync(packet, timeout.Token));

    var firstResultTask = ReadAdmissionResultAsync(firstLink, timeout.Token);
    var secondResultTask = ReadAdmissionResultAsync(secondLink, timeout.Token);
    var results = await Task.WhenAll(firstResultTask, secondResultTask);
    if (results.Count(result => result.Accepted) != 1)
        throw new InvalidOperationException("A single field ticket was not consumed exactly once.");

    var accepted = results[0].Accepted ? (Link: firstLink, Result: results[0]) : (Link: secondLink, Result: results[1]);
    if (accepted.Result.Field is not { Result: 0, WorldId: 1, MapId: 1 })
        throw new InvalidOperationException("The accepted concurrent ticket did not enter the expected Field.");

    var leaveRequest = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
    PacketHeader.Write(leaveRequest, PacketId.LeaveFieldRequest);
    await accepted.Link.SendAsync(leaveRequest, timeout.Token);
    await RequireLeaveAcknowledgementAsync(accepted.Link, timeout.Token);
}

static async Task<AdmissionResult> ReadAdmissionResultAsync(GatewayLink link, CancellationToken token)
{
    var loginSucceeded = false;
    while (true)
    {
        var packet = await link.ReceiveAsync(token);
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
        var link = await GatewayLink.OpenAsync(client, timeout.Token);
        var request = MemoryPackSerializer.Serialize(new ResumeRequest { AccountId = accountId, ResumeToken = resumeToken });
        PacketHeader.Write(request, PacketId.ResumeRequest);
        await link.SendAsync(request, timeout.Token);

        var resumeAccepted = false;
        while (true)
        {
            var packet = await link.ReceiveAsync(timeout.Token);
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
                    return new GatewaySession(client, link) { Entry = field };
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
        var link = await GatewayLink.OpenAsync(client, timeout.Token);
        var loginRequest = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
        PacketHeader.Write(loginRequest, PacketId.LoginRequest);
        await link.SendAsync(loginRequest, timeout.Token);

        var loginSucceeded = false;
        while (true)
        {
            var packet = await link.ReceiveAsync(timeout.Token);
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
                    return new GatewaySession(client, link) { Entry = field };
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

static async Task RequireLeaveAcknowledgementAsync(GatewayLink link, CancellationToken token)
{
    while (true)
    {
        var packet = await link.ReceiveAsync(token);
        if ((PacketId)PacketHeader.ReadId(packet) != PacketId.LeaveFieldResponse) continue;
        var leave = MemoryPackSerializer.Deserialize<LeaveFieldResponse>(packet)
            ?? throw new InvalidOperationException("Gateway returned an invalid leave response.");
        if (leave.Result != 0) throw new InvalidOperationException("Gateway leave was not acknowledged.");
        return;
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

sealed partial class GatewaySession(TcpClient client, GatewayLink link) : IAsyncDisposable
{
    private readonly TcpClient _client = client;
    private readonly GatewayLink _link = link;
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
                var packet = await _link.ReceiveAsync(timeout.Token);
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
        RecordCombatState(packet);
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.EntityEnter:
                var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid entity enter packet.");
                _mapId = enter.MapId;
                foreach (var player in enter.Players) _visiblePlayers[player.CharacterId] = player;
                foreach (var npc in enter.Npcs) { _visibleNpcs.Add(npc.NpcId); SeenNpcTypes.Add(npc.NpcTypeId); }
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
        await _link.SendAsync(request, timeout.Token);
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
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
            var packet = await _link.ReceiveAsync(timeout.Token);
            ApplyVision(packet);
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
            var packet = await _link.ReceiveAsync(timeout.Token);
            ApplyVision(packet);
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
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.AppearanceChanged) continue;
            var changed = MemoryPackSerializer.Deserialize<AppearanceChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid appearance change event.");
            if (changed.CharacterId == characterId && changed.Appearance.Weapon == expectedWeapon)
                return changed.Appearance;
        }
    }

    /// <summary>서버가 보낸 종료 통지의 결과 값을 받는다(P03). 연결이 먼저 끊기면 예외다.</summary>
    public async Task<short> WaitForForceCloseAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ForceClose) continue;
            return (MemoryPackSerializer.Deserialize<ForceCloseNotification>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid force close notification.")).Result;
        }
    }

    public async Task WaitForDisconnectAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                _ = await _link.ReceiveAsync(timeout.Token);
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
            await _link.SendAsync(request, CancellationToken.None);
            await Task.Delay(100);
        }
        return sequence;
    }

    /// <summary>채널을 바꿔 달라고 하고 결과 한 통을 받는다(P14).</summary>
    public async Task<ChannelChangeResponse> ChangeChannelAsync(int channelId)
    {
        await SendAsync(new ChannelChangeRequest { ChannelId = channelId }, PacketId.ChannelChangeRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ChannelChangeResponse) continue;
            return MemoryPackSerializer.Deserialize<ChannelChangeResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid channel change response.");
        }
    }

    /// <summary>채널 변경이 성공한 뒤 도착지를 알리는 MapChanged 를 받는다(P14).</summary>
    public async Task<MapChanged> WaitForChannelChangedAsync(int expectedChannelId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.MapChanged) continue;
            var changed = MemoryPackSerializer.Deserialize<MapChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid map change response.");
            if (changed.ChannelId != expectedChannelId)
                throw new InvalidOperationException($"Channel change landed on channel {changed.ChannelId}, expected {expectedChannelId}.");
            return changed;
        }
    }

    public async Task WaitForMapChangedAsync(int expectedMapId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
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

    private QuestCommandResponse? _serviceQuestResponse;

    public async Task SendQuestAsync(QuestCommand command, int questId, string commandId)
    {
        if (command == QuestCommand.List)
        {
            await SendAsync(new QuestCommandRequest { Command = (byte)command }, PacketId.QuestCommandRequest);
            return;
        }
        var origin = await VisitServiceAsync(103);
        await SendAsync(new QuestCommandRequest { Command = (byte)command, QuestId = questId, CommandId = commandId, ServiceId = 103 }, PacketId.QuestCommandRequest);
        _serviceQuestResponse = await WaitForAsync<QuestCommandResponse>(PacketId.QuestCommandResponse, response => response.CommandId == commandId);
        await MoveToPointAsync(origin.X, origin.Y);
    }

    public Task<QuestListResponse> WaitForQuestListAsync() => WaitForAsync<QuestListResponse>(PacketId.QuestListResponse, _ => true);
    public Task<QuestCommandResponse> WaitForQuestCommandAsync() => _serviceQuestResponse is { } response
        ? Task.FromResult(response) : WaitForAsync<QuestCommandResponse>(PacketId.QuestCommandResponse, _ => true);

    public async Task<NpcKilled> KillNpcAsync(long npcId)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await SendAsync(new AttackNpcRequest { NpcId = npcId }, PacketId.AttackNpcRequest);
            await Task.Delay(850);
        }
        return await WaitForAsync<NpcKilled>(PacketId.NpcKilled, killed => killed.NpcId == npcId);
    }

    public async Task<MailEntry[]> RequestMailAsync()
    {
        await SendAsync(new MailListRequest(), PacketId.MailListRequest);
        var response = await WaitForAsync<MailListResponse>(PacketId.MailListResponse, _ => true);
        if (response.Result != 0) throw new InvalidOperationException($"Mail list failed with result {response.Result}.");
        return response.Mails;
    }

    public async Task<MailClaimResponse> ClaimMailAsync(long mailId, string commandId)
    {
        await SendAsync(new MailClaimRequest { MailId = mailId, CommandId = commandId }, PacketId.MailClaimRequest);
        return await WaitForAsync<MailClaimResponse>(PacketId.MailClaimResponse, response => response.CommandId == commandId);
    }

    public async Task<DiscardItemResponse> DiscardItemAsync(long characterItemId)
    {
        var commandId = Guid.NewGuid().ToString("N");
        await SendAsync(new DiscardItemRequest { CharacterItemId = characterItemId, CommandId = commandId }, PacketId.DiscardItemRequest);
        return await WaitForAsync<DiscardItemResponse>(PacketId.DiscardItemResponse, response => response.CommandId == commandId);
    }

    public Task SendRankingAsync(RankingBoard board, bool snapshot)
        => SendAsync(new RankingRequest { Board = (byte)board, Snapshot = snapshot, Offset = 0, Count = 10 }, PacketId.RankingRequest);

    public Task<RankingResponse> WaitForRankingAsync() => WaitForAsync<RankingResponse>(PacketId.RankingResponse, _ => true);

    public async Task<ShopCommandResponse> ShopAsync(ShopCommand command, int itemCode, long characterItemId, int quantity)
    {
        var commandId = Guid.NewGuid().ToString("N");
        var origin = await VisitServiceAsync(101);
        await SendAsync(new ShopCommandRequest
        {
            CommandId = commandId, Command = (byte)command, ItemCode = itemCode,
            CharacterItemId = characterItemId, Quantity = quantity, ServiceId = 101,
        }, PacketId.ShopCommandRequest);
        var response = await WaitForAsync<ShopCommandResponse>(PacketId.ShopCommandResponse, response => response.CommandId == commandId);
        await MoveToPointAsync(origin.X, origin.Y);
        return response;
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
                var packet = await _link.ReceiveAsync(timeout.Token);
                var received = (PacketId)PacketHeader.ReadId(packet);
                ApplyVision(packet);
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

    public async ValueTask DisposeAsync()
    {
        await _link.DisposeAsync();
        _client.Dispose();
    }

    private async Task SendAsync<T>(T message, PacketId packetId) where T : PacketBase
    {
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _link.SendAsync(packet, timeout.Token);
    }

}

/// <summary>
/// Gateway 로 붙은 연결 하나. 손교환(P01)을 끝내고 봉인을 넣고 뺀다.
///
/// 검증이 실제 클라이언트와 <b>같은 경로</b>를 밟아야 의미가 있다. 여기만 평문으로 두면
/// "암호화를 켠 서버"를 시험한 것이 아니라 "암호화를 끈 서버"를 시험한 것이 된다.
/// </summary>
sealed class GatewayLink : IAsyncDisposable
{
    /// <summary>고정할 Gateway 인증서 지문. 비어 있으면 손교환을 하지 않고 평문으로 붙는다.</summary>
    public static string ServerThumbprint { get; set; } = string.Empty;

    private readonly NetworkStream _stream;
    private readonly ClientLinkCipher? _cipher;

    private GatewayLink(NetworkStream stream, ClientLinkCipher? cipher)
    {
        _stream = stream;
        _cipher = cipher;
    }

    public static async Task<GatewayLink> OpenAsync(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        return new GatewayLink(stream, await ClientLinkClient.HandshakeAsync(stream, ServerThumbprint, token));
    }

    public async Task SendAsync(byte[] packet, CancellationToken token)
        => await _stream.WriteAsync(_cipher is { } cipher ? cipher.Seal(packet) : packet, token);

    public async Task<byte[]> ReceiveAsync(CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactlyAsync(header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        if (size is < PacketHeader.Size or > SecureFrame.MaxSize)
            throw new InvalidOperationException("Gateway returned an invalid frame length.");

        var packet = new byte[size];
        Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
        await ReadExactlyAsync(packet.AsMemory(PacketHeader.Size), token);
        if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
            throw new InvalidOperationException("Gateway frame failed authentication.");
        return packet;
    }

    private async Task ReadExactlyAsync(Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer[offset..], token);
            if (read == 0) throw new IOException("Gateway closed the connection.");
            offset += read;
        }
    }

    public ValueTask DisposeAsync()
    {
        _cipher?.Dispose();
        _stream.Dispose();
        return ValueTask.CompletedTask;
    }
}
