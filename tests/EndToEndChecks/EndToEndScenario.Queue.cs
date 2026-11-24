using System.Net.Http.Json;
using System.Text.Json;
using SharedProtocol;
using static GatewayEntry;
using static JsonResponse;

// 입장 대기열: 서버가 순번을 밀어 주고, 자리가 나면 같은 스트림으로 입장 티켓을 내려 준다.
sealed partial class EndToEndScenario
{
    /// <summary>
    /// 줄에 선 사람에게 순번을 서버가 밀어 준다.
    ///
    /// 정원이 1인 로그인 서버에 두 계정을 붙인다. 앞사람이 들어가 있는 동안 뒷사람은 스트림을 열어 두고
    /// <b>다시 묻지 않는다</b>. 앞사람이 나가면 그 스트림으로 입장 티켓이 그대로 내려온다.
    /// </summary>
    public async Task VerifyQueuePositionPushAsync()
    {
        var (firstAccount, firstToken, firstNick) = await CreateQueueAccountAsync("a");
        var (secondAccount, secondToken, secondNick) = await CreateQueueAccountAsync("b");

        // 앞사람이 정원 하나를 차지한다. 실제로 Field 까지 들어가야 접속 집합에 남는다.
        // 앞사람도 같은 스트림으로 들어간다 — 앞선 검사가 남긴 접속이 아직 안 빠졌으면 여기서도 줄을 설 수 있다.
        var firstEnter = await ReadQueueStreamAsync(firstAccount, firstToken, firstNick, []);
        if (ReadInt32(firstEnter, "result") != 0)
        {
            throw new InvalidOperationException($"The queue holder could not enter. Result={ReadInt32(firstEnter, "result")}.");
        }

        await using var holder = await OpenGatewayEntryAsync(GatewayHost, GatewayPort, firstAccount,
            ReadString(firstEnter, "enterFieldToken"), 1, 1);

        // 뒷사람은 스트림 하나만 열고 기다린다. 순번은 서버가 밀어 준다.
        var positions = new List<int>();
        var admitted = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = Task.Run(async () =>
        {
            try
            {
                admitted.TrySetResult(await ReadQueueStreamAsync(secondAccount, secondToken, secondNick, positions));
            }
            catch (Exception exception)
            {
                admitted.TrySetException(exception);
            }
        });
        await WaitForPushedPositionAsync(positions);

        // 같은 계정은 한 스트림만 가질 수 있다. 두 번째 연결은 입장 대기 대신 명시적인 오류 한 줄로 끝난다.
        var duplicate = await ReadQueueStreamAsync(secondAccount, secondToken, secondNick, []);
        if (ReadInt32(duplicate, "result") != LoginApiErrorCode.QueueStreamBusy)
        {
            throw new InvalidOperationException("A duplicate queue stream was not rejected for the same account.");
        }

        await VerifyQueueStreamLimitPerAddressAsync();

        // 앞사람이 나가면 자리가 비고, 열려 있던 스트림으로 입장 티켓이 내려온다.
        await holder.LeaveAsync();
        var result = await admitted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await stream;
        if (ReadInt32(result, "result") != 0 || string.IsNullOrWhiteSpace(ReadString(result, "enterFieldToken")))
        {
            throw new InvalidOperationException($"The queue stream did not deliver a ticket. Result={ReadInt32(result, "result")}.");
        }

        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, GatewayPort, secondAccount, ReadString(result, "enterFieldToken"));
        Console.WriteLine($"Queue position push check passed (pushed positions: {string.Join(", ", positions)}).");
    }

    // 순번이 밀려 올 때까지 기다린다. 클라이언트는 이 동안 아무것도 보내지 않는다.
    private static async Task WaitForPushedPositionAsync(List<int> positions)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (positions.Count == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        if (positions.Count == 0)
        {
            throw new InvalidOperationException("The server did not push a queue position.");
        }

        if (positions[0] < 1)
        {
            throw new InvalidOperationException($"The pushed queue position was {positions[0]}.");
        }
    }

    // 한 IP는 세 스트림까지만 열 수 있다. 이미 열린 second 스트림에 서로 다른 두 계정을 더해 셋을 만들고,
    // 네 번째는 HTTP 429로 즉시 거절되는지 확인한다.
    private async Task VerifyQueueStreamLimitPerAddressAsync()
    {
        var (thirdAccount, thirdToken, thirdNick) = await CreateQueueAccountAsync("c");
        var (fourthAccount, fourthToken, fourthNick) = await CreateQueueAccountAsync("d");
        var (fifthAccount, fifthToken, fifthNick) = await CreateQueueAccountAsync("e");

        using var extraStreamsCancellation = new CancellationTokenSource();
        var thirdPositions = new List<int>();
        var fourthPositions = new List<int>();
        var thirdStream = Task.Run(() =>
            ReadQueueStreamAsync(thirdAccount, thirdToken, thirdNick, thirdPositions, extraStreamsCancellation.Token));
        var fourthStream = Task.Run(() =>
            ReadQueueStreamAsync(fourthAccount, fourthToken, fourthNick, fourthPositions, extraStreamsCancellation.Token));
        var streamLimitDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while ((thirdPositions.Count == 0 || fourthPositions.Count == 0) && DateTimeOffset.UtcNow < streamLimitDeadline)
        {
            await Task.Delay(100);
        }

        if (thirdPositions.Count == 0 || fourthPositions.Count == 0)
        {
            throw new InvalidOperationException("The additional queue streams did not stay open.");
        }

        using (var fourthRequest = QueueRequest(fifthAccount, fifthToken, fifthNick))
        using (var fourthResponse = await _http.SendAsync(fourthRequest, HttpCompletionOption.ResponseHeadersRead))
        {
            if ((int)fourthResponse.StatusCode != 429)
            {
                throw new InvalidOperationException($"The fourth queue stream returned {(int)fourthResponse.StatusCode} instead of 429.");
            }
        }

        extraStreamsCancellation.Cancel();
        try
        {
            await Task.WhenAll(thirdStream, fourthStream);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>대기열 스트림을 끝까지 읽는다. 순번은 모아 두고, 입장 응답이 오면 그것을 돌려준다.</summary>
    private async Task<JsonElement> ReadQueueStreamAsync(long queueAccountId, string queueAuthToken, string queueNickname,
        List<int> positions, CancellationToken token = default)
    {
        using var request = QueueRequest(queueAccountId, queueAuthToken, queueNickname);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            throw new InvalidOperationException("The queue endpoint did not answer with a server-sent event stream.");
        }

        using var body = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(body);
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line["data: ".Length..]);
            var payload = document.RootElement.Clone();
            if (ReadInt32(payload, "result") == LoginApiErrorCode.LoginQueued)
            {
                positions.Add(ReadInt32(payload, "queuePosition"));
                continue;
            }

            return payload;
        }

        throw new InvalidOperationException("The queue stream closed before a decision arrived.");
    }

    private static HttpRequestMessage QueueRequest(long queueAccountId, string queueAuthToken, string queueNickname)
        => new(HttpMethod.Post, "EnterFieldQueue")
        {
            Content = JsonContent.Create(
                new { accountId = queueAccountId, authToken = queueAuthToken, worldId = 1, nickName = queueNickname }),
        };

    /// <summary>계정을 만들고 로그인해 월드 1 에 궁수 캐릭터를 하나 만든다. 대기열·Gateway 교체 검사가 쓰는 별도 계정이다.</summary>
    private async Task<(long AccountId, string AuthToken, string Nickname)> CreateQueueAccountAsync(string tag)
    {
        var queueEmail = $"q{tag}{_suffix}@example.com";
        var queueNickname = $"Q{tag}{_suffix}";
        await RequireSuccessAsync("CreateAccount", await PostAsync("CreateAccount", new { email = queueEmail, password = Password }));
        var queueLogin = await RequireSuccessAsync("Login",
            await PostAsync("Login", new { email = queueEmail, password = Password, clientVersion = ClientBuild.Version }));
        var queueAccountId = ReadInt64(queueLogin, "accountId");
        var queueAuthToken = ReadString(queueLogin, "authToken");

        var queueDefaults = await RequireSuccessAsync("CharacterCreationDefaults",
            await PostAsync("CharacterCreationDefaults", new { accountId = queueAccountId, authToken = queueAuthToken }));
        var createInfo = CharacterCreateInfo.FromDefaults(queueDefaults.GetProperty("defaults"), queueNickname,
            CharacterBodyType.Female, CharacterClassCode.Archer);
        await RequireSuccessAsync("CreateCharacter", await PostAsync("CreateCharacter", new
        {
            accountId = queueAccountId,
            authToken = queueAuthToken,
            worldId = 1,
            createCharacterInfo = createInfo,
        }));
        return (queueAccountId, queueAuthToken, queueNickname);
    }
}
