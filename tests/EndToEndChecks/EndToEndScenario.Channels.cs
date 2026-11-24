using static JsonResponse;

// 채널: 입장 때 고르는 채널과 게임 안에서 바꾸는 채널.
sealed partial class EndToEndScenario
{
    /// <summary>
    /// 같은 맵의 다른 채널로 들어가지는지 본다.
    ///
    /// 채널마다 Field 프로세스가 따로 있고, 그 목록은 설정이 아니라 등록소에서 온다.
    /// Field 는 자기 채널이 아닌 입장을 거절하므로, 입장 응답의 채널이 요청한 값과 같다는 것이
    /// 곧 "Gateway 가 그 채널의 Field 로 라우팅했다"는 증거다.
    /// </summary>
    private async Task VerifyChannelSelectionAsync()
    {
        var openChannels = OpenChannelsOfWorldOne();
        if (openChannels.Length < 2)
        {
            throw new InvalidOperationException(
                $"World 1 is serving {openChannels.Length} channel(s); the channel check needs at least two.");
        }

        foreach (var channelId in openChannels)
        {
            var channelEnter = await RequireSuccessAsync($"EnterField channel {channelId}", await PostAsync("EnterField",
                new { accountId = _accountId, authToken = _authToken, worldId = 1, channelId, nickName = _nickname }));
            if (ReadInt32(channelEnter, "channelId") != channelId)
            {
                throw new InvalidOperationException(
                    $"EnterField assigned channel {ReadInt32(channelEnter, "channelId")} instead of {channelId}.");
            }

            await using var session = await OpenPrimaryGatewayAsync(channelEnter);
            if (session.Entry.ChannelId != channelId)
            {
                throw new InvalidOperationException($"Field entry reported channel {session.Entry.ChannelId} instead of {channelId}.");
            }

            await session.LeaveAsync();
        }

        // 열려 있지 않은 채널은 입장 자체가 거절돼야 한다. 통과시키면 Gateway 가 라우트를 못 찾아 조용히 실패한다.
        var closed = await PostAsync("EnterField",
            new { accountId = _accountId, authToken = _authToken, worldId = 1, channelId = openChannels.Max() + 7, nickName = _nickname });
        if (ReadInt32(closed, "result") == 0)
        {
            throw new InvalidOperationException("EnterField accepted a channel that no Field is serving.");
        }

        Console.WriteLine($"Channel selection check passed for channels [{string.Join(", ", openChannels)}].");
    }

    /// <summary>
    /// 게임 안에서 채널을 바꾼다.
    ///
    /// 재입장이 아니라 <b>서 있던 자리 그대로</b> 옮겨져야 한다. 그래서 보는 것이 셋이다 —
    /// 결과가 성공인가, 뒤이어 온 MapChanged 의 채널이 바뀌었는가, 맵과 자리는 그대로인가.
    /// 없는 채널을 고르면 거절이 돌아오고 그 자리에 그대로 남아 있어야 한다.
    /// </summary>
    private async Task VerifyInGameChannelChangeAsync()
    {
        var openChannels = OpenChannelsOfWorldOne();
        if (openChannels.Length < 2)
        {
            throw new InvalidOperationException("The in-game channel change check needs at least two open channels.");
        }

        var from = openChannels[0];
        var to = openChannels[1];
        var channelEnter = await RequireSuccessAsync("EnterField for channel change", await PostAsync("EnterField",
            new { accountId = _accountId, authToken = _authToken, worldId = 1, channelId = from, nickName = _nickname }));
        await using var session = await OpenPrimaryGatewayAsync(channelEnter);

        // 없는 채널부터 시도한다. 거절당한 뒤에도 그 자리에 남아 있어야 다음 요청이 통한다.
        var refused = await session.ChangeChannelAsync(openChannels.Max() + 7);
        if (refused.Result == 0)
        {
            throw new InvalidOperationException("The Gateway accepted a channel that no Field is serving.");
        }

        var changed = await session.ChangeChannelAsync(to);
        if (changed.Result != 0 || changed.ChannelId != to)
        {
            throw new InvalidOperationException($"In-game channel change failed. Result={changed.Result} Channel={changed.ChannelId}.");
        }

        var moved = await session.WaitForChannelChangedAsync(to);
        if (moved.MapId != 1)
        {
            throw new InvalidOperationException($"Channel change moved the character to map {moved.MapId}.");
        }

        await session.LeaveAsync();
        Console.WriteLine($"In-game channel change check passed ({from} -> {to}).");
    }

    /// <summary>로그인 때 받은 월드 목록에서 월드 1 이 열어 둔 채널 번호들.</summary>
    private int[] OpenChannelsOfWorldOne() => _worlds.GetProperty("worldList").EnumerateArray()
        .First(world => ReadInt32(world, "id") == 1)
        .GetProperty("channels").EnumerateArray().Select(channel => channel.GetInt32()).ToArray();
}
