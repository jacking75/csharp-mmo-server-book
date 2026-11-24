using System.Net.Sockets;
using MemoryPack;
using SharedProtocol;

/// <summary>클라이언트가 Enter·Delta·Leave를 쌓아 만든 "지금 보이는 것".</summary>
sealed record VisionState(int MapId, PlayerEnterData[] Players);

/// <summary>Gateway 에 입장한 클라이언트 세션 하나. 받은 시야 패킷을 쌓아 두고, 요청을 보내 응답을 기다린다.</summary>
sealed partial class GatewaySession(TcpClient client, GatewayLink link) : IAsyncDisposable
{
    private readonly TcpClient _client = client;
    private readonly GatewayLink _link = link;
    private bool _left;
    private string _lastSnapshot = "no vision packet received";

    // 시야는 Enter로 들어오고 Leave로 빠진다. 그래서 클라이언트가 "지금 무엇이 보이는가"를 직접 들고 있어야 한다.
    private readonly Dictionary<long, PlayerEnterData> _visiblePlayers = [];
    private readonly HashSet<long> _visibleNpcs = [];
    private int _mapId;

    /// <summary>입장 응답. 재개 토큰이 여기 실려 온다.</summary>
    public FieldEnterResponse Entry { get; init; } = new();

    /// <summary>서버에 알리지 않고 연결만 끊는다. 지하철에서 신호가 끊긴 것과 같은 상황을 만든다.</summary>
    public void AbortConnection()
    {
        _left = true;
        _client.Client.Close(0);
        _client.Close();
    }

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
                _lastSnapshot = DescribeVision();
                if (characterIds.All(_visiblePlayers.ContainsKey) && (!requireNpc || _visibleNpcs.Count > 0))
                {
                    return new VisionState(_mapId, _visiblePlayers.Values.ToArray());
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Expected vision state was not received. Expected=[{string.Join(',', characterIds)}]"
                + $" RequireNpc={requireNpc} Seen={_lastSnapshot}");
        }
    }

    private string DescribeVision()
    {
        var players = string.Join(',', _visiblePlayers.Values.Select(player => $"{player.CharacterId}@({player.X},{player.Y})"));
        return $"Self={Entry.CharacterId}@({Entry.SpawnX},{Entry.SpawnY}) Map={_mapId}, Players=[{players}], Npcs={_visibleNpcs.Count}";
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
                foreach (var player in enter.Players)
                {
                    _visiblePlayers[player.CharacterId] = player;
                }

                foreach (var npc in enter.Npcs)
                {
                    _visibleNpcs.Add(npc.NpcId);
                    SeenNpcTypes.Add(npc.NpcTypeId);
                }

                break;

            case PacketId.EntityLeave:
                var leave = MemoryPackSerializer.Deserialize<EntityLeave>(packet)
                    ?? throw new InvalidOperationException("Gateway returned an invalid entity leave packet.");
                foreach (var characterId in leave.Players)
                {
                    _visiblePlayers.Remove(characterId);
                }

                foreach (var npcId in leave.Npcs)
                {
                    _visibleNpcs.Remove(npcId);
                }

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
        if (_left)
        {
            return;
        }

        var request = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
        PacketHeader.Write(request, PacketId.LeaveFieldRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _link.SendAsync(request, timeout.Token);

        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.LeaveFieldResponse)
            {
                continue;
            }

            var leave = MemoryPackSerializer.Deserialize<LeaveFieldResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid leave response.");
            if (leave.Result != 0)
            {
                throw new InvalidOperationException("Gateway leave was not acknowledged.");
            }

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
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.EquipmentInventoryResponse)
            {
                continue;
            }

            var response = MemoryPackSerializer.Deserialize<EquipmentInventoryResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid equipment inventory response.");
            if (response.Result != 0)
            {
                throw new InvalidOperationException($"Equipment inventory request failed. Result={response.Result}.");
            }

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
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ChangeEquipmentResponse)
            {
                continue;
            }

            var response = MemoryPackSerializer.Deserialize<ChangeEquipmentResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid equipment change response.");
            if (response.CommandId != commandId || response.Result != 0)
            {
                throw new InvalidOperationException($"Equipment change failed. Result={response.Result}, CommandId={response.CommandId}.");
            }

            return response.State;
        }
    }

    public async Task<PlayerAppearance> WaitForAppearanceAsync(long characterId, int expectedWeapon)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.AppearanceChanged)
            {
                continue;
            }

            var changed = MemoryPackSerializer.Deserialize<AppearanceChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid appearance change event.");
            if (changed.CharacterId == characterId && changed.Appearance.Weapon == expectedWeapon)
            {
                return changed.Appearance;
            }
        }
    }

    /// <summary>서버가 보낸 종료 통지의 결과 값을 받는다. 연결이 먼저 끊기면 예외다.</summary>
    public async Task<short> WaitForForceCloseAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ForceClose)
            {
                continue;
            }

            var notification = MemoryPackSerializer.Deserialize<ForceCloseNotification>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid force close notification.");
            return notification.Result;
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
            var request = MemoryPackSerializer.Serialize(
                new MoveInput { Sequence = ++sequence, DirectionX = directionX, DirectionY = directionY });
            PacketHeader.Write(request, PacketId.MoveInput);
            await _link.SendAsync(request, CancellationToken.None);
            await Task.Delay(100);
        }

        return sequence;
    }

    /// <summary>채널을 바꿔 달라고 하고 결과 한 통을 받는다.</summary>
    public async Task<ChannelChangeResponse> ChangeChannelAsync(int channelId)
    {
        await SendAsync(new ChannelChangeRequest { ChannelId = channelId }, PacketId.ChannelChangeRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.ChannelChangeResponse)
            {
                continue;
            }

            return MemoryPackSerializer.Deserialize<ChannelChangeResponse>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid channel change response.");
        }
    }

    /// <summary>채널 변경이 성공한 뒤 도착지를 알리는 MapChanged 를 받는다.</summary>
    public async Task<MapChanged> WaitForChannelChangedAsync(int expectedChannelId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.MapChanged)
            {
                continue;
            }

            var changed = MemoryPackSerializer.Deserialize<MapChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid map change response.");
            if (changed.ChannelId != expectedChannelId)
            {
                throw new InvalidOperationException($"Channel change landed on channel {changed.ChannelId}, expected {expectedChannelId}.");
            }

            return changed;
        }
    }

    public async Task WaitForMapChangedAsync(int expectedMapId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var packet = await _link.ReceiveAsync(timeout.Token);
            if ((PacketId)PacketHeader.ReadId(packet) != PacketId.MapChanged)
            {
                continue;
            }

            var changed = MemoryPackSerializer.Deserialize<MapChanged>(packet)
                ?? throw new InvalidOperationException("Gateway returned an invalid map change response.");
            if (changed.MapId != expectedMapId)
            {
                throw new InvalidOperationException($"Gateway transferred to map {changed.MapId}, expected {expectedMapId}.");
            }

            return;
        }
    }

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
                if (seen.Count < 40)
                {
                    seen.Add(received);
                }

                if (received != packetId)
                {
                    continue;
                }

                var message = MemoryPackSerializer.Deserialize<T>(packet);
                if (message is not null && match(message))
                {
                    return message;
                }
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
