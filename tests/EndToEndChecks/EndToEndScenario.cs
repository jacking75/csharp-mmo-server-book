using System.Net.Http.Json;
using System.Text.Json;
using SharedProtocol;
using static GatewayEntry;
using static JsonResponse;

readonly record struct WorldTwoTicket(long AccountId, string Ticket);

/// <summary>
/// 로그인 API 와 Gateway 를 실제 클라이언트처럼 써서 로컬 서버 전체를 검사한다.
/// 이 파일은 실행 모드별 흐름과 공통 도우미를 두고, 주제별 검사는 같은 이름의 partial 파일에 둔다.
/// </summary>
sealed partial class EndToEndScenario
{
    private const string Password = "E2ePass123!";

    private readonly EndToEndOptions _options;
    private readonly HttpClient _http;
    private readonly string _suffix;
    private readonly string _email;
    private readonly string _nickname;

    // 주 계정의 로그인 결과. SignUpMainAccountAsync 가 채운다.
    private long _accountId;
    private string _authToken = string.Empty;
    private JsonElement _worlds;

    public EndToEndScenario(EndToEndOptions options, HttpClient http)
    {
        _options = options;
        _http = http;
        _suffix = Guid.NewGuid().ToString("N")[..6];
        _email = $"e2e{_suffix}@example.com";
        _nickname = $"E{_suffix}";
    }

    private string GatewayHost => _options.GatewayHost;

    private int GatewayPort => _options.GatewayPort;

    private int SecondaryGatewayPort => _options.SecondaryGatewayPort;

    /// <summary>다른 실행이 준비해 둔 월드 2 입장 티켓(--ticket)을 Gateway 에서 쓰고 정상 퇴장한다.</summary>
    public async Task ConsumePreparedTicketAsync()
    {
        if (_options.TicketAccountId <= 0)
        {
            throw new InvalidOperationException("--account-id must be supplied with --ticket.");
        }

        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, GatewayPort, _options.TicketAccountId, _options.TicketToConsume, 2, 1);
        Console.WriteLine("World 2 prepared ticket entry and normal leave check passed.");
    }

    /// <summary>주 계정을 만들고 로그인해 월드 목록을 받는다. 캐릭터 생성에 쓸 정보를 돌려준다.</summary>
    public async Task<CharacterCreateInfo> SignUpMainAccountAsync()
    {
        await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email = _email, password = Password }));
        var login = await RequireSuccessAsync("Login",
            await PostAsync("Login", new { email = _email, password = Password, clientVersion = ClientBuild.Version }));
        _accountId = ReadInt64(login, "accountId");
        _authToken = ReadString(login, "authToken");

        _worlds = await RequireSuccessAsync("WorldList",
            await PostAsync("WorldList", new { accountId = _accountId, authToken = _authToken }));
        if (_worlds.GetProperty("worldList").GetArrayLength() < 2)
        {
            throw new InvalidOperationException("WorldList did not return both local worlds.");
        }

        var defaults = await RequireSuccessAsync("CharacterCreationDefaults",
            await PostAsync("CharacterCreationDefaults", new { accountId = _accountId, authToken = _authToken }));
        var classCode = _options.BossOnly ? CharacterClassCode.Warrior : CharacterClassCode.Archer;
        return CharacterCreateInfo.FromDefaults(defaults.GetProperty("defaults"), _nickname, CharacterBodyType.Female, classCode);
    }

    /// <summary>월드 2 에만 캐릭터를 만들어 입장한다. 티켓 파일을 주면 입장하지 않고 티켓만 남긴다.</summary>
    public async Task RunWorldTwoOnlyAsync(CharacterCreateInfo createInfo)
    {
        await RequireSuccessAsync("CreateCharacter world 2", await PostAsync("CreateCharacter",
            new { accountId = _accountId, authToken = _authToken, worldId = 2, createCharacterInfo = createInfo }));
        var worldTwoOnlyEnter = await RequireSuccessAsync("EnterField world 2",
            await PostAsync("EnterField", new { accountId = _accountId, authToken = _authToken, worldId = 2, nickName = _nickname }));
        if (!string.IsNullOrWhiteSpace(_options.WorldTwoTicketFile))
        {
            var ticket = new WorldTwoTicket(_accountId, ReadString(worldTwoOnlyEnter, "enterFieldToken"));
            await File.WriteAllTextAsync(_options.WorldTwoTicketFile, JsonSerializer.Serialize(ticket));
            Console.WriteLine("World 2 field ticket prepared.");
            return;
        }

        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, GatewayPort, _accountId, ReadString(worldTwoOnlyEnter, "enterFieldToken"), 2, 1);
        Console.WriteLine("World 2 entry and normal leave check passed.");
    }

    /// <summary>두 월드에 캐릭터를 만들고 월드 격리와 체형·클래스 보존을 확인한다. 월드 1 캐릭터 번호를 돌려준다.</summary>
    public async Task<long> CreateMainCharactersAsync(CharacterCreateInfo createInfo)
    {
        await RequireSuccessAsync("CreateCharacter world 1", await PostAsync("CreateCharacter",
            new { accountId = _accountId, authToken = _authToken, worldId = 1, createCharacterInfo = createInfo }));
        await RequireSuccessAsync("CreateCharacter world 2", await PostAsync("CreateCharacter", new
        {
            accountId = _accountId, authToken = _authToken, worldId = 2, createCharacterInfo = createInfo with { Nickname = $"W{_suffix}" }
        }));

        var worldOneCharacters = await RequireSuccessAsync("CharacterList world 1",
            await PostAsync("CharacterList", new { accountId = _accountId, authToken = _authToken, worldId = 1 }));
        var worldTwoCharacters = await RequireSuccessAsync("CharacterList world 2",
            await PostAsync("CharacterList", new { accountId = _accountId, authToken = _authToken, worldId = 2 }));
        if (!ContainsNickname(worldOneCharacters, _nickname) || ContainsNickname(worldTwoCharacters, _nickname))
        {
            throw new InvalidOperationException("Character world isolation check failed.");
        }

        var worldOneCharacterId = FindCharacterId(worldOneCharacters, _nickname);
        var worldOneCharacter = FindCharacter(worldOneCharacters, _nickname);
        if (ReadInt32(worldOneCharacter, "bodyType") != (byte)CharacterBodyType.Female
            || ReadInt32(worldOneCharacter, "classCode") != createInfo.ClassCode)
        {
            throw new InvalidOperationException("Character body type and class were not preserved by CharacterList.");
        }

        return worldOneCharacterId;
    }

    public async Task RunBossPlaythroughAsync(long characterId)
    {
        await BossPlaythrough.PrepareAsync(_options.GameDatabasePath, characterId, _accountId, _nickname);
        await BossPlaythrough.RunAsync(async () =>
        {
            var entered = await EnterWorldOneAsync("Boss EnterField");
            return await OpenPrimaryGatewayAsync(entered);
        });
    }

    /// <summary>입장해 있는 동안 바깥 스크립트가 서버 장애를 일으킨다. 준비 신호를 파일로 남기고 연결이 끊길 때까지 기다린다.</summary>
    public async Task VerifyActiveSessionDisconnectAsync(long characterId)
    {
        var disconnectEnter = await EnterWorldOneAsync("EnterField for disconnect check");
        await using var disconnectSession = await OpenPrimaryGatewayAsync(disconnectEnter);
        await disconnectSession.WaitForSnapshotAsync([characterId], requireNpc: true);

        await File.WriteAllTextAsync(_options.DisconnectReadyFile, JsonSerializer.Serialize(new { accountId = _accountId, characterId }));
        await disconnectSession.WaitForDisconnectAsync();
        Console.WriteLine("Active Gateway session disconnect check passed.");
    }

    public async Task RunFullSuiteAsync(long characterId)
    {
        var enter = await EnterWorldOneAsync("EnterField");
        var ticket = ReadString(enter, "enterFieldToken");
        await VerifyLeaveAndImmediateReentryAsync(ticket);

        var concurrentEnter = await EnterWorldOneAsync("EnterField for concurrent ticket check");
        await VerifySingleTicketConsumptionAsync(GatewayHost, GatewayPort, SecondaryGatewayPort, _accountId,
            ReadString(concurrentEnter, "enterFieldToken"));

        var worldTwoEnter = await RequireSuccessAsync("EnterField world 2",
            await PostAsync("EnterField", new { accountId = _accountId, authToken = _authToken, worldId = 2, nickName = $"W{_suffix}" }));
        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, 25217, _accountId, ReadString(worldTwoEnter, "enterFieldToken"), 2, 1);

        await VerifyMultiGatewaySnapshotsAndNpcAsync(characterId);
        await VerifyContentFeaturesAsync(characterId);
        // 채널 검사도 포털 전이보다 먼저 한다. 캐릭터가 맵 1(보통 맵)에 있어야 "고른 채널로 들어간다"를 볼 수 있다 —
        // 맵 2는 인스턴스 맵이라 채널을 사람이 고르지 않고 서버가 배정한다.
        await VerifyChannelSelectionAsync();
        await VerifyInGameChannelChangeAsync();
        // 재개 검사는 포털 전이보다 먼저 한다. 전이 검사가 캐릭터를 맵 2에 두고 끝나기 때문이다.
        await VerifySessionResumeAsync(characterId);
        await VerifyPortalTransferAndReentryAsync(characterId);

        Console.WriteLine("Local HTTP, world isolation, multi-Gateway admission, and normal leave checks passed.");
    }

    private async Task<JsonElement> PostAsync(string path, object body)
    {
        using var response = await _http.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> RequireSuccessAsync(string operation, JsonElement response)
    {
        if (ReadInt32(response, "result") != 0)
        {
            throw new InvalidOperationException($"{operation} returned a non-success result.");
        }

        return await Task.FromResult(response);
    }

    /// <summary>주 계정 캐릭터로 월드 1 입장 티켓을 받는다.</summary>
    private async Task<JsonElement> EnterWorldOneAsync(string operation)
        => await RequireSuccessAsync(operation,
            await PostAsync("EnterField", new { accountId = _accountId, authToken = _authToken, worldId = 1, nickName = _nickname }));

    /// <summary>입장 응답의 티켓으로 주 Gateway 에 붙는다.</summary>
    private Task<GatewaySession> OpenPrimaryGatewayAsync(JsonElement enter, int expectedMapId = 1)
        => OpenGatewayEntryAsync(GatewayHost, GatewayPort, _accountId, ReadString(enter, "enterFieldToken"), 1, expectedMapId);
}
