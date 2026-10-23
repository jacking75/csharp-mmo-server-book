using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using MemoryPack;
using SharedProtocol;

/// <summary>
/// 봇 한 개의 수명이다. 계정 생성 → 로그인 → 캐릭터 생성 → 입장 → 랜덤 워크 + 주기적 스킬 → 퇴장.
/// 실제 클라이언트와 같은 순서로 HTTP와 TCP를 쓰고, 측정값은 공개 속성으로 남긴다.
/// </summary>
sealed class LoadBot(int index, string tag, HttpClient http, string gatewayHost, int gatewayPort, int worldId,
    long measureFrom, long deadline, float spread, float wanderRadius, string gatewayThumbprint, int channelId)
{
    // 서버는 초당 30회를 넘는 이동 입력을 3회까지만 봐준 뒤 이동을 막는다(PlayerState.SetInput).
    // 최소 주기 50ms는 초당 20회라 그 한도 아래다.
    private const int MoveIntervalMinMs = 50;
    private const int MoveIntervalMaxMs = 100;
    private const int TurnIntervalMs = 500;
    private const int SkillRetryMs = 1000;

    // 봇이 포털을 밟아 다른 맵으로 넘어가면 "맵 1에 N명"이라는 측정 조건이 흐트러진다.
    // 포털 위치는 서버와 같은 맵 자료(MapCatalog)에서 읽는다. 하드코딩하면 맵에 포털이 늘 때 조용히 어긋난다.
    // 흩어질 자리는 포털에서 이만큼 떨어진 곳으로 고르고, 걷다가 이 거리 안으로 다가가면 방향을 돌린다.
    private const float PortalKeepOut = 200f;
    private const float PortalLookAhead = 100f;

    // 맵 1(6400×4096)의 안쪽. 바깥 두 타일은 넘어갈 수 없는 산맥이라 그보다 넉넉히 잡는다.
    private const float MapMinX = 320f;
    private const float MapMaxX = 6080f;
    private const float MapMinY = 320f;
    private const float MapMaxY = 3776f;

    private readonly ConcurrentQueue<(uint Sequence, long SentAt)> _pendingMoves = new();
    private readonly Dictionary<int, long> _skillReadyAt = [];
    private TcpClient? _client;
    private NetworkStream? _stream;
    // 클라이언트 구간 암호화. 지문을 주지 않으면 null 이고 예전처럼 평문으로 붙는다.
    private ClientLinkCipher? _cipher;
    private long _characterId;
    private long _enteredAt;
    private long _droppedAt;
    private long _lastSnapshotAt;
    private float _spawnX;
    private float _spawnY;
    // 이 봇이 맴돌 자리. spread가 0이면 스폰과 같다(기준선 재현용).
    private float _homeX;
    private float _homeY;
    private uint _sequence;
    private bool _leaving;
    // 죽으면 서버가 이동·스킬을 모두 막는다. 봇이 시체로 남아 표본을 왜곡하지 않게 부활할 수 있는 시각을 들고 있는다.
    private long _reviveAt;
    private volatile bool _dead;
    private volatile SkillData[] _skills = [];
    private volatile Vision _vision = new(0f, 0f);
    // 서버가 보내 준 시야. 수신 루프만 고치고, 보내는 쪽은 _vision 스냅샷으로 읽는다.
    private readonly Dictionary<long, (float X, float Y)> _visibleNpcs = [];
    private readonly HashSet<long> _visiblePlayers = [];

    public int Index => index;
    public bool Entered { get; private set; }
    public string? Failure { get; private set; }
    public int Disconnects { get; private set; }
    public int MapId { get; private set; }

    /// <summary>이 봇이 들어간 채널. 서버가 실제로 배정한 값이라 분산이 됐는지 이 값으로 본다.</summary>
    public int ChannelId { get; private set; }
    public long MovesSent { get; private set; }
    public long SkillsUsed { get; private set; }
    public long Deaths { get; private set; }
    public long ReceivedBytes { get; private set; }
    public long SnapshotCount { get; private set; }
    public long SnapshotBytes { get; private set; }
    public List<double> MoveRttMs { get; } = [];
    public List<double> SnapshotIntervalMs { get; } = [];

    /// <summary>시야에 들어와 있던 다른 캐릭터 수의 표본. AOI가 실제로 좁히고 있는지를 이 값으로 본다.</summary>
    public List<double> VisiblePlayerSamples { get; } = [];
    public List<double> VisibleNpcSamples { get; } = [];

    /// <summary>이 봇이 측정 구간에 실제로 접속해 있던 시간(초). 도중에 끊겼으면 끊긴 시각까지만 센다.</summary>
    public double MeasuredSeconds => Entered
        ? Math.Max(0d, ElapsedMs(Math.Max(_enteredAt, measureFrom), _droppedAt == 0 ? deadline : Math.Min(deadline, _droppedAt)) / 1000d)
        : 0d;

    public async Task RunAsync()
    {
        try
        {
            await EnterAsync();
        }
        catch (Exception exception)
        {
            Failure = exception.Message;
            Dispose();
            return;
        }

        using var session = new CancellationTokenSource();
        var receive = ReceiveAsync(session.Token);
        try
        {
            await SendAsync(new SkillListRequest(), PacketId.SkillListRequest, session.Token);
            await PlayAsync(session.Token);
            _leaving = true;
            await SendAsync(new LeaveFieldRequest(), PacketId.LeaveFieldRequest, session.Token);
        }
        catch (Exception exception)
        {
            // 여기서 _leaving을 세우지 않는다. 정상 퇴장이 아니었다는 사실을 수신 루프가 끊김으로 세어야 한다.
            Failure ??= exception.Message;
        }

        // 퇴장 응답을 받으면 수신 루프가 스스로 끝난다. 응답이 없으면 5초 뒤 접는다.
        session.CancelAfter(TimeSpan.FromSeconds(5));
        await receive;
        Dispose();
    }

    private async Task EnterAsync()
    {
        var email = $"load{tag}@example.com";
        var password = "LoadPass123!";
        var nickname = $"L{tag}";

        await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email, password }));
        var login = await RequireSuccessAsync("Login", await PostAsync("Login", new { email, password, clientVersion = ClientBuild.Version }));
        var accountId = ReadInt64(login, "accountId");
        var authToken = ReadString(login, "authToken");
        var defaults = await RequireSuccessAsync("CharacterCreationDefaults", await PostAsync("CharacterCreationDefaults", new { accountId, authToken }));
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
        // 채널을 실어 보낸다. 이것이 없으면 서버가 고른 한 채널로 봇이 전부 몰려,
        // Field 를 여러 대 띄워 놓고도 한 대만 부하를 받는다.
        var enter = await RequireSuccessAsync("EnterField", await PostAsync("EnterField", new { accountId, authToken, worldId, channelId, nickName = nickname }));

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
                        if (!loginSucceeded || field.Result != 0)
                            throw new InvalidOperationException($"Gateway refused the field entry. Result={field.Result}.");
                        _client = client;
                        _stream = stream;
                        return field;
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

    /// <summary>이동 입력과 스킬 사용을 종료 시각까지 반복한다.</summary>
    private async Task PlayAsync(CancellationToken token)
    {
        var random = new Random(index * 7919 + 17);
        var turnTicks = Ticks(TurnIntervalMs);
        var direction = (X: (sbyte)0, Y: (sbyte)0);
        var nextTurn = 0L;

        while (Stopwatch.GetTimestamp() < deadline)
        {
            var now = Stopwatch.GetTimestamp();
            if (now >= nextTurn)
            {
                direction = ChooseDirection(random);
                nextTurn = now + turnTicks;
            }

            // 보내기 전에 큐에 넣는다. 스냅샷이 먼저 도착해 왕복 지연이 부풀려지는 일을 막는다.
            var input = new MoveInput { Sequence = ++_sequence, DirectionX = direction.X, DirectionY = direction.Y };
            _pendingMoves.Enqueue((input.Sequence, Stopwatch.GetTimestamp()));
            await SendAsync(input, PacketId.MoveInput, token);
            // 측정 구간에서 보낸 것만 센다. 왕복 지연 표본 수와 나란히 놓으면 응답받지 못한 입력이 드러난다.
            if (now >= measureFrom) MovesSent++;

            if (_dead && now >= _reviveAt) await SendAsync(new ReviveRequest(), PacketId.ReviveRequest, token);
            else if (!_dead) await TryUseSkillAsync(now, token);
            await Task.Delay(random.Next(MoveIntervalMinMs, MoveIntervalMaxMs + 1), token);
        }
    }

    /// <summary>
    /// 맴돌 자리를 정한다. spread가 0이면 전부 스폰에 몰려 기준선(AOI 이전) 조건을 그대로 재현하고,
    /// 값을 주면 봇들이 그만큼 흩어진다 — AOI는 위치에 따라 보내는 양이 달라지므로 이 값이 곧 측정 조건이다.
    /// </summary>
    private void ChooseHome()
    {
        if (spread <= 0f) { _homeX = _spawnX; _homeY = _spawnY; return; }
        var random = new Random(index * 31 + 7);
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var x = Math.Clamp(_spawnX + (float)(random.NextDouble() * 2 - 1) * spread, MapMinX, MapMaxX);
            var y = Math.Clamp(_spawnY + (float)(random.NextDouble() * 2 - 1) * spread, MapMinY, MapMaxY);
            if (DistanceToNearestPortal(x, y) < PortalKeepOut) continue;
            _homeX = x;
            _homeY = y;
            return;
        }
        _homeX = _spawnX;
        _homeY = _spawnY;
    }

    /// <summary>맴돌 자리에서 멀어지면 그쪽으로 돌아온다. 포털을 밟으면 맵이 바뀌어 측정 조건이 흐트러지므로 포털에도 다가가지 않는다.</summary>
    private (sbyte X, sbyte Y) ChooseDirection(Random random)
    {
        var vision = _vision;
        var dx = vision.X - _homeX;
        var dy = vision.Y - _homeY;
        if (dx * dx + dy * dy > wanderRadius * wanderRadius)
            return ((sbyte)Math.Sign(-dx), (sbyte)Math.Sign(-dy));

        var direction = ((sbyte)random.Next(-1, 2), (sbyte)random.Next(-1, 2));
        // 가려는 쪽이 포털 근처이고 지금보다 포털에 가까워지면 반대로 간다. 이미 포털 근처에서 멀어지는 방향은 막지 않는다.
        var ahead = DistanceToNearestPortal(vision.X + direction.Item1 * PortalLookAhead, vision.Y + direction.Item2 * PortalLookAhead);
        if (ahead < PortalKeepOut && ahead < DistanceToNearestPortal(vision.X, vision.Y))
            return ((sbyte)-direction.Item1, (sbyte)-direction.Item2);
        return direction;
    }

    /// <summary>지금 있는 맵의 가장 가까운 포털 가장자리까지의 거리. 포털이 없거나 맵을 모르면 무한대다.</summary>
    private float DistanceToNearestPortal(float x, float y)
    {
        if (!SharedWorld.MapCatalog.TryGet(MapId, out var map)) return float.MaxValue;
        var nearest = float.MaxValue;
        foreach (var portal in map.Portals)
        {
            var dx = Math.Max(0f, Math.Max(portal.X - x, x - (portal.X + portal.Width)));
            var dy = Math.Max(0f, Math.Max(portal.Y - y, y - (portal.Y + portal.Height)));
            nearest = Math.Min(nearest, MathF.Sqrt(dx * dx + dy * dy));
        }
        return nearest;
    }

    /// <summary>쿨다운이 끝난 스킬을 하나 쓴다. 적을 겨냥하는 스킬은 사거리 안에 NPC가 있을 때만 쓴다.</summary>
    private async Task TryUseSkillAsync(long now, CancellationToken token)
    {
        foreach (var skill in _skills)
        {
            if (!SkillReady(skill.SkillId, now)) continue;

            var targetNpcId = (SkillTarget)skill.Target == SkillTarget.Enemy ? NearestNpcInRange(skill.Range) : 0L;
            if ((SkillTarget)skill.Target == SkillTarget.Enemy && targetNpcId == 0)
            {
                StartCooldown(skill.SkillId, now, SkillRetryMs);
                continue;
            }

            // 서버가 SkillUsed로 실제 쿨다운을 알려 주면 그 값으로 덮어쓴다.
            StartCooldown(skill.SkillId, now, skill.CooldownMs);
            await SendAsync(new UseSkillRequest { SkillId = skill.SkillId, TargetNpcId = targetNpcId }, PacketId.UseSkillRequest, token);
            return;
        }
    }

    private bool SkillReady(int skillId, long now)
    {
        lock (_skillReadyAt) return !_skillReadyAt.TryGetValue(skillId, out var readyAt) || now >= readyAt;
    }

    private void StartCooldown(int skillId, long now, int cooldownMs)
    {
        lock (_skillReadyAt) _skillReadyAt[skillId] = now + Ticks(cooldownMs);
    }

    private long NearestNpcInRange(float range)
    {
        var vision = _vision;
        var best = 0L;
        var bestDistance = range * range;
        foreach (var (npcId, position) in vision.Npcs)
        {
            var dx = position.X - vision.X;
            var dy = position.Y - vision.Y;
            var distance = dx * dx + dy * dy;
            if (distance > bestDistance) continue;
            bestDistance = distance;
            best = npcId;
        }
        return best;
    }

    private async Task ReceiveAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(_stream!, token);
                var now = Stopwatch.GetTimestamp();
                var measuring = now >= measureFrom && now < deadline;
                if (measuring) ReceivedBytes += packet.Length;
                // 시야 패킷 세 종류의 바이트를 함께 센다. 예전 스냅샷 한 통에 해당하는 양이다.
                var id = (PacketId)PacketHeader.ReadId(packet);
                if (measuring && id is PacketId.EntityEnter or PacketId.EntityDelta or PacketId.EntityLeave)
                    SnapshotBytes += packet.Length;

                switch ((PacketId)PacketHeader.ReadId(packet))
                {
                    case PacketId.EntityEnter:
                        HandleEnter(packet);
                        break;
                    case PacketId.EntityDelta:
                        HandleDelta(packet, now, measuring);
                        break;
                    case PacketId.EntityLeave:
                        HandleLeave(packet);
                        break;
                    case PacketId.SkillListResponse:
                        // 쿨다운이 짧은 스킬부터 시도한다.
                        var list = MemoryPackSerializer.Deserialize<SkillListResponse>(packet);
                        if (list is not null) _skills = [.. list.Skills.OrderBy(skill => skill.CooldownMs)];
                        break;
                    case PacketId.SkillUsed:
                        HandleSkillUsed(packet, now, measuring);
                        break;
                    case PacketId.PlayerDied:
                        var died = MemoryPackSerializer.Deserialize<PlayerDied>(packet);
                        if (died is not null && died.CharacterId == _characterId)
                        {
                            _dead = true;
                            _reviveAt = now + Ticks(died.ReviveWaitMs);
                            Deaths++;
                        }
                        break;
                    case PacketId.PlayerRevived:
                        var revived = MemoryPackSerializer.Deserialize<PlayerRevived>(packet);
                        if (revived is not null && revived.CharacterId == _characterId && revived.Result == (short)ReviveResult.None) _dead = false;
                        break;
                    case PacketId.LeaveFieldResponse:
                        return;
                    case PacketId.ForceClose:
                        Drop("Gateway closed the session.");
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!_leaving) Drop("The bot did not leave normally.");
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            if (!_leaving) Drop(exception.Message);
        }
    }

    /// <summary>연결이 끊겼다. 끊긴 시각을 남겨야 초당 수신 바이트를 접속해 있던 시간으로만 나눈다.</summary>
    private void Drop(string reason)
    {
        Disconnects++;
        Failure ??= reason;
        _droppedAt = Stopwatch.GetTimestamp();
    }

    private void HandleEnter(byte[] packet)
    {
        var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet);
        if (enter is null) return;
        MapId = enter.MapId;
        foreach (var player in enter.Players)
            if (player.CharacterId != _characterId) _visiblePlayers.Add(player.CharacterId);
        foreach (var npc in enter.Npcs)
            _visibleNpcs[npc.NpcId] = (WorldCoordinate.Decode(npc.X), WorldCoordinate.Decode(npc.Y));
    }

    private void HandleLeave(byte[] packet)
    {
        var leave = MemoryPackSerializer.Deserialize<EntityLeave>(packet);
        if (leave is null) return;
        foreach (var characterId in leave.Players) _visiblePlayers.Remove(characterId);
        foreach (var npcId in leave.Npcs) _visibleNpcs.Remove(npcId);
    }

    /// <summary>
    /// delta는 바뀐 것이 없어도 매 주기 온다. 그래서 왕복 지연과 수신 주기를 여기서 잰다 —
    /// 예전 WorldSnapshot이 하던 역할과 같은 자리다.
    /// </summary>
    private void HandleDelta(byte[] packet, long now, bool measuring)
    {
        var delta = MemoryPackSerializer.Deserialize<EntityDelta>(packet);
        if (delta is null) return;
        MapId = delta.MapId;
        foreach (var npc in delta.Npcs)
            if (_visibleNpcs.ContainsKey(npc.NpcId)) _visibleNpcs[npc.NpcId] = (WorldCoordinate.Decode(npc.X), WorldCoordinate.Decode(npc.Y));

        _vision = new Vision(delta.SelfX, delta.SelfY, _visibleNpcs.ToArray());
        AckMoves(delta.LastProcessedInputSequence, now);

        if (!measuring)
        {
            _lastSnapshotAt = now;
            return;
        }

        SnapshotCount++;
        if (_lastSnapshotAt > 0) SnapshotIntervalMs.Add(ElapsedMs(_lastSnapshotAt, now));
        _lastSnapshotAt = now;
        VisiblePlayerSamples.Add(_visiblePlayers.Count);
        VisibleNpcSamples.Add(_visibleNpcs.Count);
    }

    private void HandleSkillUsed(byte[] packet, long now, bool measuring)
    {
        var used = MemoryPackSerializer.Deserialize<SkillUsed>(packet);
        if (used is null || used.CharacterId != _characterId) return;
        var failed = used.Result != (short)SkillUseResult.None;
        if (!failed && measuring) SkillsUsed++;
        StartCooldown(used.SkillId, now, failed ? SkillRetryMs : used.CooldownMs);
    }

    /// <summary>서버가 처리했다고 알린 입력 번호까지를 왕복 지연 표본으로 옮긴다.</summary>
    private void AckMoves(uint acknowledged, long now)
    {
        while (_pendingMoves.TryPeek(out var pending) && pending.Sequence <= acknowledged)
        {
            if (!_pendingMoves.TryDequeue(out pending)) break;
            if (pending.SentAt >= measureFrom) MoveRttMs.Add(ElapsedMs(pending.SentAt, now));
        }
    }

    private async Task SendAsync<T>(T message, PacketId packetId, CancellationToken token) where T : PacketBase
    {
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        await _stream!.WriteAsync(Seal(packet), token);
    }

    private void Dispose()
    {
        _cipher?.Dispose();
        _cipher = null;
        _stream?.Dispose();
        _client?.Dispose();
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

    private async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactlyAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        // 봉인된 프레임은 안쪽보다 헤더와 인증 태그만큼 길다.
        if (size is < PacketHeader.Size || size > SecureFrame.MaxSize)
            throw new InvalidOperationException("Gateway returned an invalid frame length.");

        var packet = new byte[size];
        Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
        await ReadExactlyAsync(stream, packet.AsMemory(PacketHeader.Size), token);
        if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
            throw new InvalidOperationException("Gateway frame failed authentication.");
        return packet;
    }

    /// <summary>봉인이 걸려 있으면 봉인해서, 아니면 그대로 보낸다.</summary>
    private byte[] Seal(byte[] packet) => _cipher is { } cipher ? cipher.Seal(packet) : packet;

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

    private static int ReadInt32(JsonElement element, string property) => element.GetProperty(property).GetInt32();
    private static long ReadInt64(JsonElement element, string property) => element.GetProperty(property).GetInt64();
    private static string ReadString(JsonElement element, string property) => element.GetProperty(property).GetString()
        ?? throw new InvalidOperationException($"Response property {property} is missing.");

    private static double ElapsedMs(long from, long to) => (to - from) * 1000d / Stopwatch.Frequency;
    private static long Ticks(int milliseconds) => milliseconds * Stopwatch.Frequency / 1000;

    /// <summary>수신 루프가 보내는 쪽에 알려 주는 최신 시야. 통째로 바꿔 끼워 찢어진 값을 읽지 않는다.</summary>
    private sealed record Vision(float X, float Y, KeyValuePair<long, (float X, float Y)>[] Npcs)
    {
        public Vision(float x, float y) : this(x, y, []) { }
    }
}
