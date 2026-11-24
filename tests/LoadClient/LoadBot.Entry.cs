using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using MemoryPack;
using SharedProtocol;

// 계정 생성부터 Field 입장까지. 실제 클라이언트와 같은 순서로 HTTP 와 TCP 를 밟는다.
sealed partial class LoadBot
{
    private async Task EnterAsync()
    {
        var email = $"load{tag}@example.com";
        var password = "LoadPass123!";
        var nickname = $"L{tag}";

        await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email, password }));
        var login = await RequireSuccessAsync("Login",
            await PostAsync("Login", new { email, password, clientVersion = ClientBuild.Version }));
        var accountId = ReadInt64(login, "accountId");
        var authToken = ReadString(login, "authToken");

        await CreateCharacterAsync(accountId, authToken, nickname);

        // 채널을 실어 보낸다. 이것이 없으면 서버가 고른 한 채널로 봇이 전부 몰려,
        // Field 를 여러 대 띄워 놓고도 한 대만 부하를 받는다.
        var enter = await RequireSuccessAsync("EnterField",
            await PostAsync("EnterField", new { accountId, authToken, worldId, channelId, nickName = nickname }));

        var field = await ConnectAsync(accountId, ReadString(enter, "enterFieldToken"));
        _characterId = field.CharacterId;
        _spawnX = field.SpawnX;
        _spawnY = field.SpawnY;
        MapId = field.MapId;
        ChannelId = field.ChannelId;
        _vision = new Vision(field.SpawnX, field.SpawnY);
        ChooseHome();
        _enteredAt = Stopwatch.GetTimestamp();
        Entered = true;
    }

    // 서버가 알려 준 기본 외형으로 궁수 캐릭터를 만든다.
    private async Task CreateCharacterAsync(long accountId, string authToken, string nickname)
    {
        var defaults = await RequireSuccessAsync("CharacterCreationDefaults",
            await PostAsync("CharacterCreationDefaults", new { accountId, authToken }));
        var look = defaults.GetProperty("defaults");

        await RequireSuccessAsync("CreateCharacter", await PostAsync("CreateCharacter", new
        {
            accountId,
            authToken,
            worldId,
            createCharacterInfo = new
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
                helmet = ReadInt32(look, "helmet"),
            },
        }));
    }

    private async Task<FieldEnterResponse> ConnectAsync(long accountId, string ticket)
    {
        // 왕복 지연을 재므로 Nagle을 끈다. 실제 게임 클라이언트도 같은 설정을 쓴다.
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await client.ConnectAsync(gatewayHost, gatewayPort, timeout.Token);
            var stream = client.GetStream();

            // 실제 클라이언트와 같은 순서다 — 손교환이 먼저고 로그인이 그다음이다.
            _cipher = await ClientLinkClient.HandshakeAsync(stream, gatewayThumbprint, timeout.Token);
            var loginRequest = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
            PacketHeader.Write(loginRequest, PacketId.LoginRequest);
            await stream.WriteAsync(Seal(loginRequest), timeout.Token);

            var field = await WaitForFieldEntryAsync(stream, timeout.Token);
            _client = client;
            _stream = stream;
            return field;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // 로그인 응답과 Field 입장 응답을 차례로 기다린다. 둘 다 성공해야 입장이다.
    private async Task<FieldEnterResponse> WaitForFieldEntryAsync(NetworkStream stream, CancellationToken token)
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
                    loginSucceeded = login.Result == 0;
                    break;

                case PacketId.FieldEnterResponse:
                    var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                    if (!loginSucceeded || field.Result != 0)
                    {
                        throw new InvalidOperationException($"Gateway refused the field entry. Result={field.Result}.");
                    }

                    return field;

                case PacketId.ForceClose:
                    throw new InvalidOperationException("Gateway rejected the field ticket.");
            }
        }
    }

    private async Task<JsonElement> PostAsync(string path, object body)
    {
        using var response = await http.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return document.RootElement.Clone();
    }

    private static Task<JsonElement> RequireSuccessAsync(string operation, JsonElement response)
        => ReadInt32(response, "result") == 0
            ? Task.FromResult(response)
            : throw new InvalidOperationException($"{operation} returned result {ReadInt32(response, "result")}.");

    private static int ReadInt32(JsonElement element, string property) => element.GetProperty(property).GetInt32();
    private static long ReadInt64(JsonElement element, string property) => element.GetProperty(property).GetInt64();
    private static string ReadString(JsonElement element, string property) => element.GetProperty(property).GetString()
        ?? throw new InvalidOperationException($"Response property {property} is missing.");
}
