using static GatewayEntry;
using static JsonResponse;

// 세션 수명: 퇴장 직후 재입장, 끊긴 세션 재개, 포털 전이 뒤 재입장.
sealed partial class EndToEndScenario
{
    /// <summary>
    /// 퇴장 응답 뒤 기다리지 않고 같은 캐릭터를 다시 입장시킨다. writer lease가 실패 경로에 남으면 여기서 Busy가 된다.
    /// </summary>
    private async Task VerifyLeaveAndImmediateReentryAsync(string ticket)
    {
        await using (var session = await OpenGatewayEntryAsync(GatewayHost, GatewayPort, _accountId, ticket, 1, 1))
        {
            await session.LeaveAsync();
        }

        var reenter = await EnterWorldOneAsync("EnterField immediately after leave");
        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, GatewayPort, _accountId, ReadString(reenter, "enterFieldToken"));

        // 저장 주기(5초) 바로 앞까지 입력을 보내 퇴장과 주기 저장이 겹치는 경로를 다섯 번 확인한다.
        // 이동하지 않는 입력이라 포털 전이 없이 저장 타이밍만 재현한다.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var overlap = await EnterWorldOneAsync($"EnterField for periodic-save leave {attempt}");
            await using var session = await OpenPrimaryGatewayAsync(overlap);
            await session.MoveForAsync(0, 0, 0, TimeSpan.FromMilliseconds(4900));
            await session.LeaveAsync();
        }
    }

    /// <summary>
    /// 끊긴 세션이 재개 토큰으로 이어 붙는지 본다.
    /// 로그인부터 다시 하지 않고, 캐릭터가 월드에 그대로 남아 있어야 한다.
    /// </summary>
    private async Task VerifySessionResumeAsync(long characterId)
    {
        var enter = await EnterWorldOneAsync("EnterField for resume check");
        var session = await OpenPrimaryGatewayAsync(enter);
        var resumeToken = session.Entry.ResumeToken;
        if (string.IsNullOrWhiteSpace(resumeToken))
        {
            throw new InvalidOperationException("Field entry did not issue a resume token.");
        }

        await session.WaitForSnapshotAsync([characterId], requireNpc: false);

        // 퇴장을 알리지 않고 연결만 끊는다. 서버는 유예 시간 동안 캐릭터를 붙잡고 있어야 한다.
        session.AbortConnection();

        await using var resumed = await ResumeGatewayEntryAsync(GatewayHost, GatewayPort, _accountId, resumeToken, characterId);
        // 재개하면 서버가 시야를 처음부터 다시 보내므로 내 캐릭터가 Enter로 돌아와야 한다.
        var vision = await resumed.WaitForSnapshotAsync([characterId], requireNpc: false);
        if (vision.MapId != 1)
        {
            throw new InvalidOperationException("Resumed session did not return to the same map.");
        }

        // 같은 토큰을 두 번 쓸 수 없어야 한다. 이미 이어 붙였으므로 남은 토큰은 무효다.
        if (await CanResumeAsync(GatewayHost, GatewayPort, _accountId, resumeToken))
        {
            throw new InvalidOperationException("A resume token was accepted twice.");
        }

        await resumed.LeaveAsync();
        Console.WriteLine("Session resume check passed.");
    }

    private async Task VerifyPortalTransferAndReentryAsync(long characterId)
    {
        var enter = await EnterWorldOneAsync("EnterField for portal transfer");
        await using var session = await OpenPrimaryGatewayAsync(enter);
        // 마을 스폰(1312, 896)에서 동굴 포털(2176, 1280)까지 걸어간다. 두 구간 모두 장식물을 피해 가는 경로다.
        var sequence = await session.MoveForAsync(0, 0, 1, TimeSpan.FromMilliseconds(1600));
        await session.MoveForAsync(sequence, 1, 0, TimeSpan.FromSeconds(4));
        await session.WaitForMapChangedAsync(2);
        await session.LeaveAsync();

        var reenter = await EnterWorldOneAsync("EnterField after portal transfer");
        await VerifyGatewayEntryAndLeaveAsync(GatewayHost, GatewayPort, _accountId, ReadString(reenter, "enterFieldToken"), 1, 2);
        Console.WriteLine($"Portal transfer and Map 2 re-entry check passed for character {characterId}.");
    }
}
