using System.Net.Sockets;
using MemoryPack;
using SharedProtocol;

/// <summary>Gateway 에 입장 티켓이나 재개 토큰을 들고 붙는 절차. 붙고 나면 <see cref="GatewaySession"/> 을 돌려준다.</summary>
static class GatewayEntry
{
    public static async Task VerifyGatewayEntryAndLeaveAsync(string host, int port, long accountId, string ticket,
        int expectedWorldId = 1, int expectedMapId = 1)
    {
        await using var session = await OpenGatewayEntryAsync(host, port, accountId, ticket, expectedWorldId, expectedMapId);
        await session.LeaveAsync();
    }

    public static async Task<GatewaySession> OpenGatewayEntryAsync(string host, int port, long accountId, string ticket,
        int expectedWorldId, int expectedMapId)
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

            var field = await ReadFieldEntryAsync(link, expectedWorldId, expectedMapId, timeout.Token);
            return new GatewaySession(client, link) { Entry = field };
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<FieldEnterResponse> ReadFieldEntryAsync(GatewayLink link, int expectedWorldId, int expectedMapId,
        CancellationToken token)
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
                    loginSucceeded = login.Result == 0;
                    break;

                case PacketId.FieldEnterResponse:
                    var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                    if (!loginSucceeded || field.Result != 0 || field.WorldId != expectedWorldId || field.MapId != expectedMapId)
                    {
                        throw new InvalidOperationException(
                            $"Gateway entered an unexpected Field. Result={field.Result}, World={field.WorldId}, Map={field.MapId},"
                            + $" expected World={expectedWorldId}, Map={expectedMapId}.");
                    }

                    if (field.MapDataVersion <= 0)
                    {
                        throw new InvalidOperationException("Field entry did not carry the map data version.");
                    }

                    return field;

                case PacketId.ForceClose:
                    throw new InvalidOperationException("Gateway rejected the field ticket.");
            }
        }
    }

    /// <summary>재개 토큰으로 다시 붙는다. 성공하면 Gateway가 입장 응답을 이어서 보낸다.</summary>
    public static async Task<GatewaySession> ResumeGatewayEntryAsync(string host, int port, long accountId, string resumeToken,
        long expectedCharacterId)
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

            var field = await ReadResumedEntryAsync(link, expectedCharacterId, timeout.Token);
            return new GatewaySession(client, link) { Entry = field };
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<FieldEnterResponse> ReadResumedEntryAsync(GatewayLink link, long expectedCharacterId, CancellationToken token)
    {
        var resumeAccepted = false;
        while (true)
        {
            var packet = await link.ReceiveAsync(token);
            switch ((PacketId)PacketHeader.ReadId(packet))
            {
                case PacketId.ResumeResponse:
                    var response = MemoryPackSerializer.Deserialize<ResumeResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid resume response.");
                    if (response.Result != 0)
                    {
                        throw new InvalidOperationException($"Gateway rejected the resume token. Result={response.Result}.");
                    }

                    resumeAccepted = true;
                    break;

                case PacketId.FieldEnterResponse:
                    var field = MemoryPackSerializer.Deserialize<FieldEnterResponse>(packet)
                        ?? throw new InvalidOperationException("Gateway returned an invalid field response.");
                    if (!resumeAccepted || field.Result != 0 || field.CharacterId != expectedCharacterId)
                    {
                        throw new InvalidOperationException(
                            $"Resumed session returned an unexpected character. Result={field.Result}, Character={field.CharacterId}.");
                    }

                    return field;

                case PacketId.ForceClose:
                    throw new InvalidOperationException("Gateway closed the resumed session.");
            }
        }
    }

    /// <summary>이미 쓴 토큰이 거절되는지 확인한다. 거절이 정상이므로 예외를 성공으로 읽는다.</summary>
    public static async Task<bool> CanResumeAsync(string host, int port, long accountId, string resumeToken)
    {
        try
        {
            await using var session = await ResumeGatewayEntryAsync(host, port, accountId, resumeToken, 0);
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or SocketException
            or OperationCanceledException)
        {
            return false;
        }
    }

    public static async Task VerifySingleTicketConsumptionAsync(string host, int firstPort, int secondPort, long accountId, string ticket)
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
        {
            throw new InvalidOperationException("A single field ticket was not consumed exactly once.");
        }

        var accepted = results[0].Accepted ? (Link: firstLink, Result: results[0]) : (Link: secondLink, Result: results[1]);
        if (accepted.Result.Field is not { Result: 0, WorldId: 1, MapId: 1 })
        {
            throw new InvalidOperationException("The accepted concurrent ticket did not enter the expected Field.");
        }

        var leaveRequest = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
        PacketHeader.Write(leaveRequest, PacketId.LeaveFieldRequest);
        await accepted.Link.SendAsync(leaveRequest, timeout.Token);
        await RequireLeaveAcknowledgementAsync(accepted.Link, timeout.Token);
    }

    private static async Task<AdmissionResult> ReadAdmissionResultAsync(GatewayLink link, CancellationToken token)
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
                    if (login.Result != 0)
                    {
                        return new AdmissionResult(false, null);
                    }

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

    private static async Task RequireLeaveAcknowledgementAsync(GatewayLink link, CancellationToken token)
    {
        while (true)
        {
            var packet = await link.ReceiveAsync(token);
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

            return;
        }
    }

    private readonly record struct AdmissionResult(bool Accepted, FieldEnterResponse? Field);
}
