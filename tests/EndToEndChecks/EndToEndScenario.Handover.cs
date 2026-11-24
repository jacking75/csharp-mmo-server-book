using System.Text.Json;
using static GatewayEntry;
using static JsonResponse;

// Gateway 무중단 교체: 내려가는 Gateway 의 세션이 다른 Gateway 로 이어지는지 본다.
sealed partial class EndToEndScenario
{
    // Gateway 가 "입장을 다른 Gateway 에게 넘겼다"고 알리는 값. 열거형은 Gateway 내부에 있으므로
    // 여기서는 규약으로 값을 고정한다 — mmorpg-server-architecture-book.html#ch03 참고.
    private const short GatewayHandoverResult = 1012;

    /// <summary>
    /// 내려가는 Gateway 가 입장을 다른 Gateway 에게 넘긴다.
    ///
    /// 예전에는 Gateway 를 내리면 그 프로세스에 붙어 있던 세션이 전부 끊기고, 캐릭터도 월드에서 나갔다.
    /// 여기서 보는 것은 <b>캐릭터가 월드에 그대로 있는가</b>이다 — 다른 Gateway 로 재개 토큰을 들고 붙었을 때
    /// 로그인도 재입장도 없이 같은 캐릭터가 같은 맵에서 이어지면 성공이다.
    ///
    /// Gateway 를 내리는 것은 바깥 스크립트가 한다(tools/local/Invoke-GatewayHandoverCheck.ps1).
    /// 준비가 끝났다는 신호를 파일로 남기고, 그 뒤에 오는 종료 통지를 기다린다.
    /// </summary>
    public async Task VerifyGatewayHandoverAsync()
    {
        var (handoverAccount, handoverToken, handoverNick) = await CreateQueueAccountAsync("h");
        var enter = await RequireSuccessAsync("EnterField for handover check",
            await PostAsync("EnterField",
                new { accountId = handoverAccount, authToken = handoverToken, worldId = 1, nickName = handoverNick }));
        var session = await OpenGatewayEntryAsync(GatewayHost, GatewayPort, handoverAccount, ReadString(enter, "enterFieldToken"), 1, 1);
        var resumeToken = session.Entry.ResumeToken;
        var characterId = session.Entry.CharacterId;
        if (string.IsNullOrWhiteSpace(resumeToken))
        {
            throw new InvalidOperationException("Field entry did not issue a resume token.");
        }

        await session.WaitForSnapshotAsync([characterId], requireNpc: false);

        // 여기서부터 바깥 스크립트가 Gateway 를 내린다.
        await File.WriteAllTextAsync(
            _options.HandoverReadyFile, JsonSerializer.Serialize(new { accountId = handoverAccount, characterId }));
        var closeResult = await session.WaitForForceCloseAsync();
        if (closeResult != GatewayHandoverResult)
        {
            throw new InvalidOperationException($"The Gateway closed with result {closeResult} instead of announcing a handover.");
        }

        await session.DisposeAsync();

        // 다른 Gateway 로 붙는다. 로그인도 새 티켓도 없이 재개 토큰 하나로 이어져야 한다.
        await using var moved = await ResumeGatewayEntryAsync(GatewayHost, SecondaryGatewayPort, handoverAccount, resumeToken, characterId);
        var vision = await moved.WaitForSnapshotAsync([characterId], requireNpc: false);
        if (vision.MapId != 1)
        {
            throw new InvalidOperationException($"The handed-over session landed on map {vision.MapId}.");
        }

        await moved.LeaveAsync();
        Console.WriteLine("Gateway handover check passed: the character stayed in the world across a Gateway restart.");
    }
}
