using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SharedProtocol;
using static JsonResponse;

// 운영 도구: 운영 API(지급·복구·이관·공지·점검·제재)와 DBWorker 내부 API(우편·위치) 호출.
sealed partial class EndToEndScenario
{
    /// <summary>
    /// 운영 도구가 넓어진 부분을 확인한다.
    ///
    /// 세 가지를 본다.
    ///   * 증설·축소 판단이 실제로 나오는가 — 값이 아니라 "판단하는 쪽이 있는가"가 요점이다.
    ///   * 치팅 검토 목록을 읽을 수 있는가. 봇이 매크로로 판정되지 않을 수 있으므로 비어 있어도 통과다.
    ///   * 아이템 복구가 <b>근거 없이는 거절하는가</b>, 그리고 접속 중인 캐릭터의 계정 이관을 막는가.
    ///
    /// 마지막 둘이 이 검증의 핵심이다. 운영 도구에서 위험한 것은 "안 되는 것"이 되는 순간이다.
    /// </summary>
    private async Task VerifyOpsToolsAsync(string opsKey, GatewaySession session, long characterId)
    {
        var maintenanceEmail = $"m-{Guid.NewGuid():N}@e.co";
        await RequireSuccessAsync("Create maintenance-check account",
            await PostAsync("CreateAccount", new { email = maintenanceEmail, password = Password }));

        await VerifyOpsReviewListsAsync(opsKey);
        await VerifyOpsGuardsAsync(opsKey, characterId);
        await VerifyOpsNoticeAsync(opsKey, session);
        await VerifyMaintenanceAndBanAsync(opsKey, maintenanceEmail);

        Console.WriteLine("Ops tool checks passed (scaling decisions, anomaly review list, item restore guard, transfer guard).");
    }

    private async Task VerifyOpsReviewListsAsync(string opsKey)
    {
        using var scaling = await SendOpsAsync(opsKey, HttpMethod.Get, "ops/scaling", body: null);
        scaling.EnsureSuccessStatusCode();
        using var scalingBody = JsonDocument.Parse(await scaling.Content.ReadAsStringAsync());
        if (!scalingBody.RootElement.TryGetProperty("worlds", out _))
        {
            throw new InvalidOperationException("The scaling endpoint did not return a decision list.");
        }

        using var anomalies = await SendOpsAsync(opsKey, HttpMethod.Get, "ops/anomaly?status=pending", body: null);
        anomalies.EnsureSuccessStatusCode();
        using var anomalyBody = JsonDocument.Parse(await anomalies.Content.ReadAsStringAsync());
        if (!anomalyBody.RootElement.TryGetProperty("reports", out _))
        {
            throw new InvalidOperationException("The anomaly endpoint did not return a review list.");
        }
    }

    private async Task VerifyOpsGuardsAsync(string opsKey, long characterId)
    {
        // 근거(게임 로그의 "잃음" 한 줄)가 없는 복구는 거절돼야 한다. 이것이 없으면 복구 경로가 곧 복사 경로다.
        using var restore = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/item/restore", new
        {
            worldId = 1, characterId, eventId = 999_999_999L, requestId = Guid.NewGuid().ToString("N"), reason = "e2e",
        });
        restore.EnsureSuccessStatusCode();
        using var restoreBody = JsonDocument.Parse(await restore.Content.ReadAsStringAsync());
        if (ReadInt32(restoreBody.RootElement, "result") == 0)
        {
            throw new InvalidOperationException("Item restore accepted an event id with no matching loss record.");
        }

        // 접속 중인 캐릭터는 옮길 수 없다. 옮기면 Field 가 들고 있는 사본이 옛 계정으로 저장된다.
        using var transfer = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/character/transfer", new
        {
            worldId = 1, characterId, targetAccountId = 999_999L, requestId = Guid.NewGuid().ToString("N"), reason = "e2e",
        });
        transfer.EnsureSuccessStatusCode();
        using var transferBody = JsonDocument.Parse(await transfer.Content.ReadAsStringAsync());
        if (ReadInt32(transferBody.RootElement, "result") == 0)
        {
            throw new InvalidOperationException("Character transfer accepted a character that is online.");
        }
    }

    private async Task VerifyOpsNoticeAsync(string opsKey, GatewaySession session)
    {
        var noticeText = $"e2e-notice-{Guid.NewGuid():N}";
        using (var notice = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/notice", new { worldId = 1, message = noticeText }))
        {
            notice.EnsureSuccessStatusCode();
        }

        var receivedNotice = await session.WaitForAsync<ServerNotice>(PacketId.ServerNotice, message => message.Message == noticeText);
        if (receivedNotice.Message != noticeText)
        {
            throw new InvalidOperationException("Ops notice was not delivered.");
        }
    }

    private async Task VerifyMaintenanceAndBanAsync(string opsKey, string maintenanceEmail)
    {
        using (var maintenance = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/maintenance",
                   new { enabled = true, message = "e2e maintenance", allowedAccountIds = Array.Empty<long>(), reason = "e2e" }))
        {
            maintenance.EnsureSuccessStatusCode();
        }

        var blockedLogin = await PostAsync("Login",
            new { email = maintenanceEmail, password = Password, clientVersion = ClientBuild.Version });
        if (ReadInt32(blockedLogin, "result") == 0)
        {
            throw new InvalidOperationException("Maintenance accepted a normal login.");
        }

        using (var maintenance = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/maintenance",
                   new { enabled = false, message = string.Empty, allowedAccountIds = Array.Empty<long>(), reason = "e2e" }))
        {
            maintenance.EnsureSuccessStatusCode();
        }

        var maintenanceLogin = await RequireSuccessAsync("Login after maintenance", await PostAsync("Login",
            new { email = maintenanceEmail, password = Password, clientVersion = ClientBuild.Version }));
        var sanctionAccountId = ReadInt64(maintenanceLogin, "accountId");
        using (var ban = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/ban",
                   new { accountId = sanctionAccountId, minutes = 1, reason = "e2e" }))
        {
            ban.EnsureSuccessStatusCode();
        }

        var bannedLogin = await PostAsync("Login",
            new { email = maintenanceEmail, password = Password, clientVersion = ClientBuild.Version });
        if (ReadInt32(bannedLogin, "result") == 0)
        {
            throw new InvalidOperationException("Banned account was able to log in.");
        }

        using (var unban = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/unban",
                   new { accountId = sanctionAccountId, reason = "e2e cleanup" }))
        {
            unban.EnsureSuccessStatusCode();
        }
    }

    private async Task<HttpResponseMessage> SendOpsAsync(string opsKey, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Ops-Key", opsKey);
        request.Headers.Add("X-Ops-Actor", "e2e");
        return await _http.SendAsync(request);
    }

    /// <summary>운영 API로 아이템을 지급한다. 거래·상점 검증이 쓸 물건을 만드는 용도다.</summary>
    private async Task GrantItemAsync(string opsKey, long characterId, int itemCode, int quantity)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/item")
        {
            Content = JsonContent.Create(new
            {
                WorldId = 1, CharacterId = characterId, ItemCode = itemCode, Quantity = quantity,
                RequestId = Guid.NewGuid().ToString("N"), Reason = "e2e"
            }),
        };
        request.Headers.Add("X-Ops-Key", opsKey);
        request.Headers.Add("X-Ops-Actor", "e2e");
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private async Task RestoreAndRequireSuccessAsync(string opsKey, long characterId, long eventId)
    {
        using var response = await SendOpsAsync(opsKey, HttpMethod.Post, "ops/item/restore", new
        {
            worldId = 1, characterId, eventId, requestId = Guid.NewGuid().ToString("N"), reason = "e2e restore",
        });
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (ReadInt32(body.RootElement, "result") != 0)
        {
            throw new InvalidOperationException("Item restore with a matching loss event failed.");
        }
    }

    private static async Task<long> WaitForItemLossEventAsync(string databasePath, long characterId, int itemCode)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT EventId FROM GameEvent WHERE EventType=@type AND CharacterId=@character AND IntA=@item"
                + " ORDER BY EventId DESC LIMIT 1";
            command.Parameters.AddWithValue("@type", GameEventType.ItemLoss);
            command.Parameters.AddWithValue("@character", characterId);
            command.Parameters.AddWithValue("@item", itemCode);
            var value = await command.ExecuteScalarAsync();
            if (value is not null)
            {
                return Convert.ToInt64(value);
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException("The discarded item did not reach the game log.");
    }

    private static async Task SendMailAsync(string internalKey, long characterId)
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
        if (result?.Result != 0)
        {
            throw new InvalidOperationException($"Offline mail send failed with result {result?.Result}.");
        }
    }

    /// <summary>DBWorker 내부 API로 writer 를 잠깐 잡아 캐릭터 위치를 바꿔 저장하고 놓아 준다.</summary>
    private static async Task PositionCharacterAsync(string internalKey, long characterId, float x, float y)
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
        {
            throw new InvalidOperationException($"Character positioning acquire failed with result {acquired.Result}.");
        }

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
            {
                throw new InvalidOperationException($"Character positioning save failed with result {saved.Result}.");
            }
        }
        finally
        {
            var released = await PostInternalAsync<object>("internal/runtime/release", new RuntimeLeaseRequest
            {
                WorldId = 1, CharacterId = characterId, OwnerId = owner, OwnerEpoch = runtime.OwnerEpoch,
                RequestId = Guid.NewGuid().ToString("N"),
            });
            if (released.Result != 0)
            {
                throw new InvalidOperationException($"Character positioning release failed with result {released.Result}.");
            }
        }
    }
}
