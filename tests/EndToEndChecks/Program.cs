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
var login = await RequireSuccessAsync("Login", await PostAsync("Login", new { email, password }));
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

async Task VerifyMultiGatewaySnapshotsAndNpcAsync(long firstCharacterId)
{
    var secondSuffix = Guid.NewGuid().ToString("N")[..6];
    var secondEmail = $"e2e{secondSuffix}@example.com";
    var secondNickname = $"P{secondSuffix}";
    await RequireSuccessAsync("Create second account", await PostAsync("CreateAccount", new { email = secondEmail, password }));
    var secondLogin = await RequireSuccessAsync("Login second account", await PostAsync("Login", new { email = secondEmail, password }));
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
        throw new InvalidOperationException("Multi-Gateway clients did not receive the expected world snapshot.");
    var firstAppearance = snapshots[0].Players.Single(player => player.CharacterId == firstCharacterId).Appearance;
    var secondAppearance = snapshots[1].Players.Single(player => player.CharacterId == secondCharacterId).Appearance;
    if (firstAppearance.BodyType != (byte)CharacterBodyType.Female || firstAppearance.ClassCode != (byte)CharacterClassCode.Archer
        || secondAppearance.BodyType != (byte)CharacterBodyType.Female || secondAppearance.ClassCode != (byte)CharacterClassCode.Mage)
        throw new InvalidOperationException("World snapshot did not preserve server character appearance identity.");

    var inventory = await first.RequestEquipmentAsync();
    if (inventory.Items.Length != 15 || inventory.Equipped.Length != 5)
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

async Task VerifyPortalTransferAndReentryAsync(long characterId)
{
    var enter = await RequireSuccessAsync("EnterField for portal transfer", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
    await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(enter, "enterFieldToken"), 1, 1);
    var sequence = await session.MoveForAsync(0, 1, 0, TimeSpan.FromSeconds(3));
    sequence = await session.MoveForAsync(sequence, 0, 1, TimeSpan.FromMilliseconds(1600));
    await session.MoveForAsync(sequence, 1, 0, TimeSpan.FromMilliseconds(750));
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
                    return new GatewaySession(client, stream);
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
readonly record struct WorldTwoTicket(long AccountId, string Ticket);

sealed class GatewaySession(TcpClient client, NetworkStream stream) : IAsyncDisposable
{
    private readonly TcpClient _client = client;
    private readonly NetworkStream _stream = stream;
    private bool _left;
    private string _lastSnapshot = "no WorldSnapshot received";

    public async Task<WorldSnapshot> WaitForSnapshotAsync(long[] characterIds, bool requireNpc)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(_stream, timeout.Token);
                if ((PacketId)PacketHeader.ReadId(packet) != PacketId.WorldSnapshot) continue;
                var snapshot = MemoryPackSerializer.Deserialize<WorldSnapshot>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid world snapshot.");
                _lastSnapshot = $"Map={snapshot.MapId}, Players=[{string.Join(',', snapshot.Players.Select(player => player.CharacterId))}], Npcs={snapshot.Npcs.Length}";
                if (characterIds.All(characterId => snapshot.Players.Any(player => player.CharacterId == characterId))
                    && (!requireNpc || snapshot.Npcs.Length > 0)) return snapshot;
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"Expected world snapshot was not received: {_lastSnapshot}");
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
