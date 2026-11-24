using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MemoryPack;
using SharedProtocol;

namespace TestClient.Networking;

public sealed class GatewayClient : IDisposable
{
    private readonly ClientNetworkOptions _options;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentQueue<GatewayEvent> _events = new();
    private TcpClient _client;
    private NetworkStream _stream;
    // 이 연결의 봉인 상태. 지문을 설정하지 않았으면 null 이고 예전처럼 평문으로 오간다.
    private ClientLinkCipher _cipher;
    private CancellationTokenSource _receiveCancellation;
    private Task _receiveTask;
    private TaskCompletionSource<LoginResponse> _loginResponse;
    private TaskCompletionSource<ResumeResponse> _resumeResponse;
    private TaskCompletionSource<FieldEnterResponse> _fieldEntry;
    private TaskCompletionSource<LeaveFieldResponse> _leaveField;
    private long _generation;

    public GatewayClient(ClientNetworkOptions options)
    {
        _options = options;
    }

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        Disconnect();
        var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.GatewayConnectTimeoutSeconds));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            _client = client;
            _stream = client.GetStream();
            // 수신 루프를 세우기 전에 손교환을 끝낸다. 그래야 첫 프레임부터 봉인된 상태로 오간다.
            _cipher = await ClientLinkClient.HandshakeAsync(_stream, _options.GatewayCertificateThumbprint, timeout.Token);
            _receiveCancellation = new CancellationTokenSource();
            var generation = Interlocked.Increment(ref _generation);
            _receiveTask = ReceiveLoopAsync(generation, _receiveCancellation.Token);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<LoginResponse> AuthenticateAsync(long accountId, string enterFieldToken,
        CancellationToken cancellationToken)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Gateway is not connected.");
        }

        var waiter = new TaskCompletionSource<LoginResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _loginResponse, waiter, null) is not null)
        {
            throw new InvalidOperationException("Gateway authentication is already pending.");
        }

        try
        {
            var request = new LoginRequest { AccountId = accountId, EnterFieldToken = enterFieldToken };
            var packet = MemoryPackSerializer.Serialize(request);
            PacketHeader.Write(packet, PacketId.LoginRequest);
            await SendAsync(packet, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.GatewayLoginTimeoutSeconds));
            return await waiter.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            Interlocked.CompareExchange(ref _loginResponse, null, waiter);
        }
    }

    /// <summary>
    /// 끊겼던 세션을 이어 붙인다. 로그인 대신 입장 때 받은 재개 토큰을 보낸다.
    /// 성공하면 Gateway가 이어서 <see cref="FieldEnterResponse"/>를 보내므로 호출자는 그것을 기다리면 된다.
    /// </summary>
    public async Task<ResumeResponse> ResumeAsync(long accountId, string resumeToken, CancellationToken cancellationToken)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Gateway is not connected.");
        }

        var waiter = new TaskCompletionSource<ResumeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _resumeResponse, waiter, null) is not null)
        {
            throw new InvalidOperationException("Gateway resume is already pending.");
        }

        try
        {
            var packet = MemoryPackSerializer.Serialize(new ResumeRequest { AccountId = accountId, ResumeToken = resumeToken });
            PacketHeader.Write(packet, PacketId.ResumeRequest);
            await SendAsync(packet, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.GatewayLoginTimeoutSeconds));
            return await waiter.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            Interlocked.CompareExchange(ref _resumeResponse, null, waiter);
        }
    }

    public async Task<FieldEnterResponse> WaitForFieldEntryAsync(CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource<FieldEnterResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _fieldEntry, waiter, null) is not null)
        {
            throw new InvalidOperationException("Field entry is already pending.");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.FieldEntryTimeoutSeconds));
            return await waiter.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            Interlocked.CompareExchange(ref _fieldEntry, null, waiter);
        }
    }

    public bool TryDequeueEvent(out GatewayEvent networkEvent) => _events.TryDequeue(out networkEvent);

    public async Task SendMoveInputAsync(uint sequence, sbyte directionX, sbyte directionY, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var input = new MoveInput { Sequence = sequence, DirectionX = directionX, DirectionY = directionY };
        var packet = MemoryPackSerializer.Serialize(input);
        PacketHeader.Write(packet, PacketId.MoveInput);
        await SendAsync(packet, cancellationToken);
    }

    /// <summary>같은 맵의 다른 채널로 옮겨 달라고 요청한다. 결과는 이벤트로 돌아온다.</summary>
    public async Task SendChannelChangeAsync(int channelId, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new ChannelChangeRequest { ChannelId = channelId });
        PacketHeader.Write(packet, PacketId.ChannelChangeRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task SendAttackNpcAsync(long npcId, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new AttackNpcRequest { NpcId = npcId });
        PacketHeader.Write(packet, PacketId.AttackNpcRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task RequestSkillListAsync(CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new SkillListRequest());
        PacketHeader.Write(packet, PacketId.SkillListRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task UseSkillAsync(int skillId, long targetNpcId, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new UseSkillRequest { SkillId = skillId, TargetNpcId = targetNpcId });
        PacketHeader.Write(packet, PacketId.UseSkillRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task RequestReviveAsync(CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new ReviveRequest());
        PacketHeader.Write(packet, PacketId.ReviveRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task DiscardItemAsync(string commandId, long characterItemId, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new DiscardItemRequest { CommandId = commandId, CharacterItemId = characterItemId });
        PacketHeader.Write(packet, PacketId.DiscardItemRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task RequestEquipmentInventoryAsync(CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new EquipmentInventoryRequest());
        PacketHeader.Write(packet, PacketId.EquipmentInventoryRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task ChangeEquipmentAsync(string commandId, byte slot, long characterItemId, long expectedVersion,
        CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var packet = MemoryPackSerializer.Serialize(new ChangeEquipmentRequest
        {
            CommandId = commandId,
            Slot = slot,
            CharacterItemId = characterItemId,
            ExpectedVersion = expectedVersion,
        });
        PacketHeader.Write(packet, PacketId.ChangeEquipmentRequest);
        await SendAsync(packet, cancellationToken);
    }

    public async Task SendShopAsync(ShopCommandRequest request, CancellationToken token)
    {
        var packet = MemoryPackSerializer.Serialize(request);
        PacketHeader.Write(packet, PacketId.ShopCommandRequest);
        await SendAsync(packet, token);
    }

    public async Task SendQuestAsync(QuestCommandRequest request, CancellationToken token)
    {
        var packet = MemoryPackSerializer.Serialize(request);
        PacketHeader.Write(packet, PacketId.QuestCommandRequest);
        await SendAsync(packet, token);
    }

    public async Task<LeaveFieldResponse> LeaveFieldAsync(CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var waiter = new TaskCompletionSource<LeaveFieldResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _leaveField, waiter, null) is not null)
            throw new InvalidOperationException("Field leave is already pending.");
        try
        {
            var packet = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
            PacketHeader.Write(packet, PacketId.LeaveFieldRequest);
            await SendAsync(packet, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.FieldEntryTimeoutSeconds));
            return await waiter.Task.WaitAsync(timeout.Token);
        }
        finally { Interlocked.CompareExchange(ref _leaveField, null, waiter); }
    }

    public void Disconnect()
    {
        Interlocked.Increment(ref _generation);
        _receiveCancellation?.Cancel();
        _receiveCancellation?.Dispose();
        _receiveCancellation = null;
        _stream?.Dispose();
        _stream = null;
        _cipher?.Dispose();
        _cipher = null;
        _client?.Dispose();
        _client = null;
        FailWaiters(new IOException("Gateway connection was closed."));
    }

    public void Dispose()
    {
        Disconnect();
        _sendLock.Dispose();
    }

    private async Task SendAsync(byte[] packet, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            if (_cipher is { } cipher) packet = cipher.Seal(packet);
            await _stream.WriteAsync(packet, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(long generation, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var header = new byte[PacketHeader.Size];
                await ReadExactAsync(header, cancellationToken);
                var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
                // 봉인된 프레임은 안쪽보다 헤더 6바이트와 인증 태그 16바이트만큼 길다.
                if (size < PacketHeader.Size || size > _options.MaxPacketLength + ClientLinkCipher.Overhead)
                {
                    throw new InvalidDataException("Gateway packet length is invalid.");
                }

                var packet = new byte[size];
                Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
                await ReadExactAsync(packet.AsMemory(PacketHeader.Size), cancellationToken);
                if (generation != Volatile.Read(ref _generation))
                {
                    return;
                }

                if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
                {
                    throw new InvalidDataException("Gateway frame failed authentication.");
                }

                Dispatch(packet);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
            or OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _generation))
            {
                _events.Enqueue(new GatewayEvent(GatewayEventType.Disconnected, exception.Message));
                FailWaiters(exception);
            }
        }
    }

    private async Task ReadExactAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer[offset..], cancellationToken);
            if (read == 0)
            {
                throw new IOException("Gateway closed the connection.");
            }

            offset += read;
        }
    }

    private void Dispatch(byte[] packet)
    {
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.LoginResponse:
                var login = MemoryPackSerializer.Deserialize<LoginResponse>(packet)
                    ?? throw new InvalidDataException("Gateway login response is invalid.");
                _loginResponse?.TrySetResult(login);
                break;
            case PacketId.FieldEnterResponse:
                var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                    ?? throw new InvalidDataException("Gateway field response is invalid.");
                _fieldEntry?.TrySetResult(field);
                break;
            case PacketId.LeaveFieldResponse:
                var leave = MemoryPackSerializer.Deserialize<LeaveFieldResponse>(packet)
                    ?? throw new InvalidDataException("Field leave response is invalid.");
                _leaveField?.TrySetResult(leave);
                break;
            case PacketId.ForceClose:
                var forceClose = MemoryPackSerializer.Deserialize<ForceCloseNotification>(packet);
                var message = forceClose is null ? "Gateway closed the connection." : $"Gateway error: {forceClose.Result}";
                _events.Enqueue(new GatewayEvent(GatewayEventType.ForceClosed, message));
                FailWaiters(new IOException(message));
                break;
            case PacketId.ResumeResponse:
                var resume = MemoryPackSerializer.Deserialize<ResumeResponse>(packet)
                    ?? throw new InvalidDataException("Gateway resume response is invalid.");
                _resumeResponse?.TrySetResult(resume);
                break;
            case PacketId.EntityEnter:
                var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet)
                    ?? throw new InvalidDataException("Entity enter is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EntityEnter, string.Empty, Enter: enter));
                break;
            case PacketId.EntityDelta:
                var delta = MemoryPackSerializer.Deserialize<EntityDelta>(packet)
                    ?? throw new InvalidDataException("Entity delta is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EntityDelta, string.Empty, Delta: delta));
                break;
            case PacketId.EntityLeave:
                var entityLeave = MemoryPackSerializer.Deserialize<EntityLeave>(packet)
                    ?? throw new InvalidDataException("Entity leave is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EntityLeave, string.Empty, Leave: entityLeave));
                break;
            case PacketId.MapChanged:
                var changed = MemoryPackSerializer.Deserialize<MapChanged>(packet)
                    ?? throw new InvalidDataException("Map change is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.MapChanged, string.Empty, MapChanged: changed));
                break;
            case PacketId.ShopCommandResponse:
                _events.Enqueue(new GatewayEvent(GatewayEventType.Shop, string.Empty,
                    Shop: MemoryPackSerializer.Deserialize<ShopCommandResponse>(packet) ?? throw new InvalidDataException("상점 응답 오류")));
                break;
            case PacketId.QuestListResponse:
                _events.Enqueue(new GatewayEvent(GatewayEventType.QuestList, string.Empty,
                    Quests: MemoryPackSerializer.Deserialize<QuestListResponse>(packet) ?? throw new InvalidDataException("퀘스트 목록 오류")));
                break;
            case PacketId.QuestCommandResponse:
                _events.Enqueue(new GatewayEvent(GatewayEventType.QuestCommand, string.Empty,
                    Quest: MemoryPackSerializer.Deserialize<QuestCommandResponse>(packet) ?? throw new InvalidDataException("퀘스트 응답 오류")));
                break;
            case PacketId.EquipmentInventoryResponse:
                var inventory = MemoryPackSerializer.Deserialize<EquipmentInventoryResponse>(packet)
                    ?? throw new InvalidDataException("Equipment inventory response is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EquipmentInventory, string.Empty, EquipmentInventory: inventory));
                break;
            case PacketId.ChangeEquipmentResponse:
                var equipment = MemoryPackSerializer.Deserialize<ChangeEquipmentResponse>(packet)
                    ?? throw new InvalidDataException("Equipment change response is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EquipmentChanged, string.Empty, EquipmentChanged: equipment));
                break;
            case PacketId.AppearanceChanged:
                var appearance = MemoryPackSerializer.Deserialize<AppearanceChanged>(packet)
                    ?? throw new InvalidDataException("Appearance change is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.AppearanceChanged, string.Empty, AppearanceChanged: appearance));
                break;
            case PacketId.SkillListResponse:
                var skills = MemoryPackSerializer.Deserialize<SkillListResponse>(packet)
                    ?? throw new InvalidDataException("Skill list response is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.SkillList, string.Empty, SkillList: skills));
                break;
            case PacketId.SkillUsed:
                var skillUsed = MemoryPackSerializer.Deserialize<SkillUsed>(packet)
                    ?? throw new InvalidDataException("Skill use notification is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.SkillUsed, string.Empty, SkillUsed: skillUsed));
                break;
            case PacketId.PlayerDied:
                var died = MemoryPackSerializer.Deserialize<PlayerDied>(packet)
                    ?? throw new InvalidDataException("Player death notification is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.PlayerDied, string.Empty, PlayerDied: died));
                break;
            case PacketId.PlayerRevived:
                var revived = MemoryPackSerializer.Deserialize<PlayerRevived>(packet)
                    ?? throw new InvalidDataException("Player revive notification is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.PlayerRevived, string.Empty, PlayerRevived: revived));
                break;
            case PacketId.CharacterProgress:
                var progress = MemoryPackSerializer.Deserialize<CharacterProgress>(packet)
                    ?? throw new InvalidDataException("Character progress is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.CharacterProgress, string.Empty, Progress: progress));
                break;
            case PacketId.NpcKilled:
                var killed = MemoryPackSerializer.Deserialize<NpcKilled>(packet)
                    ?? throw new InvalidDataException("Npc kill notification is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.NpcKilled, string.Empty, NpcKilled: killed));
                break;
            case PacketId.DiscardItemResponse:
                var discarded = MemoryPackSerializer.Deserialize<DiscardItemResponse>(packet)
                    ?? throw new InvalidDataException("Discard item response is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.ItemDiscarded, string.Empty, ItemDiscarded: discarded));
                break;
            case PacketId.EconomyRollbackNotice:
                var rolledBack = MemoryPackSerializer.Deserialize<EconomyRollbackNotice>(packet)
                    ?? throw new InvalidDataException("Economy rollback notice is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.EconomyRolledBack, string.Empty, RolledBack: rolledBack));
                break;
            case PacketId.ChannelChangeResponse:
                var channelChanged = MemoryPackSerializer.Deserialize<ChannelChangeResponse>(packet)
                    ?? throw new InvalidDataException("Channel change response is invalid.");
                _events.Enqueue(new GatewayEvent(GatewayEventType.ChannelChanged, string.Empty, ChannelChanged: channelChanged));
                break;
            default:
                // 모르는 패킷은 버린다. 서버가 먼저 새 패킷을 보내기 시작해도 옛 클라이언트가 죽지 않아야
                // 서버와 클라이언트를 따로 배포할 수 있다. 예전에는 여기서 예외를 던져 연결을 끊었다.
                break;
        }
    }

    private void FailWaiters(Exception exception)
    {
        _loginResponse?.TrySetException(exception);
        _resumeResponse?.TrySetException(exception);
        _fieldEntry?.TrySetException(exception);
        _leaveField?.TrySetException(exception);
    }
}

public enum GatewayEventType { Disconnected, ForceClosed, EntityEnter, EntityDelta, EntityLeave, MapChanged, EquipmentInventory, EquipmentChanged, AppearanceChanged, SkillList, SkillUsed, PlayerDied, PlayerRevived, CharacterProgress, NpcKilled, ItemDiscarded, ChannelChanged, Shop, QuestList, QuestCommand, EconomyRolledBack }
public readonly record struct GatewayEvent(GatewayEventType Type, string Message,
    EntityEnter Enter = null, EntityDelta Delta = null, EntityLeave Leave = null,
    MapChanged MapChanged = null, EquipmentInventoryResponse EquipmentInventory = null,
    ChangeEquipmentResponse EquipmentChanged = null, AppearanceChanged AppearanceChanged = null,
    SkillListResponse SkillList = null, SkillUsed SkillUsed = null, PlayerDied PlayerDied = null,
    PlayerRevived PlayerRevived = null, CharacterProgress Progress = null, NpcKilled NpcKilled = null,
    DiscardItemResponse ItemDiscarded = null, ChannelChangeResponse ChannelChanged = null, ShopCommandResponse Shop = null,
    QuestListResponse Quests = null, QuestCommandResponse Quest = null, EconomyRollbackNotice RolledBack = null);
