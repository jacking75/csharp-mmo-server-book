using SharedProtocol;

// ---- 6단계 콘텐츠 헬퍼 --------------------------------------------------------
//
// 세션에는 시야 패킷이 끊임없이 흘러들어오므로, 기다리는 쪽은 원하는 번호가 나올 때까지 흘려보내야 한다.
sealed partial class GatewaySession
{
    private QuestCommandResponse? _serviceQuestResponse;

    public Task SendChatAsync(ChatChannel channel, string target, string message)
        => SendAsync(new ChatRequest { Channel = (byte)channel, Target = target, Message = message }, PacketId.ChatRequest);

    public Task<ChatMessage> WaitForChatAsync(Func<ChatMessage, bool> match)
        => WaitForAsync(PacketId.ChatMessage, match);

    public Task SendPartyAsync(PartyCommand command, string target)
        => SendAsync(new PartyCommandRequest { Command = (byte)command, Target = target }, PacketId.PartyCommandRequest);

    public Task<PartyInviteNotice> WaitForPartyInviteAsync()
        => WaitForAsync<PartyInviteNotice>(PacketId.PartyInviteNotice, _ => true);

    public Task<PartyStateNotice> WaitForPartyStateAsync(Func<PartyStateNotice, bool> match)
        => WaitForAsync(PacketId.PartyStateNotice, match);

    public Task SendSocialAsync(SocialCommand command, string target)
        => SendAsync(new SocialCommandRequest { Command = (byte)command, Target = target }, PacketId.SocialCommandRequest);

    public Task<SocialStateResponse> WaitForSocialAsync(Func<SocialStateResponse, bool> match)
        => WaitForAsync(PacketId.SocialStateResponse, match);

    public async Task SendQuestAsync(QuestCommand command, int questId, string commandId)
    {
        if (command == QuestCommand.List)
        {
            await SendAsync(new QuestCommandRequest { Command = (byte)command }, PacketId.QuestCommandRequest);
            return;
        }

        var origin = await VisitServiceAsync(103);
        await SendAsync(new QuestCommandRequest
        {
            Command = (byte)command, QuestId = questId, CommandId = commandId, ServiceId = 103
        }, PacketId.QuestCommandRequest);
        _serviceQuestResponse = await WaitForAsync<QuestCommandResponse>(PacketId.QuestCommandResponse,
            response => response.CommandId == commandId);
        await MoveToPointAsync(origin.X, origin.Y);
    }

    public Task<QuestListResponse> WaitForQuestListAsync() => WaitForAsync<QuestListResponse>(PacketId.QuestListResponse, _ => true);

    public Task<QuestCommandResponse> WaitForQuestCommandAsync() => _serviceQuestResponse is { } response
        ? Task.FromResult(response)
        : WaitForAsync<QuestCommandResponse>(PacketId.QuestCommandResponse, _ => true);

    public async Task<NpcKilled> KillNpcAsync(long npcId)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await SendAsync(new AttackNpcRequest { NpcId = npcId }, PacketId.AttackNpcRequest);
            await Task.Delay(850);
        }

        return await WaitForAsync<NpcKilled>(PacketId.NpcKilled, killed => killed.NpcId == npcId);
    }

    public async Task<MailEntry[]> RequestMailAsync()
    {
        await SendAsync(new MailListRequest(), PacketId.MailListRequest);
        var response = await WaitForAsync<MailListResponse>(PacketId.MailListResponse, _ => true);
        if (response.Result != 0)
        {
            throw new InvalidOperationException($"Mail list failed with result {response.Result}.");
        }

        return response.Mails;
    }

    public async Task<MailClaimResponse> ClaimMailAsync(long mailId, string commandId)
    {
        await SendAsync(new MailClaimRequest { MailId = mailId, CommandId = commandId }, PacketId.MailClaimRequest);
        return await WaitForAsync<MailClaimResponse>(PacketId.MailClaimResponse, response => response.CommandId == commandId);
    }

    public async Task<DiscardItemResponse> DiscardItemAsync(long characterItemId)
    {
        var commandId = Guid.NewGuid().ToString("N");
        await SendAsync(new DiscardItemRequest { CharacterItemId = characterItemId, CommandId = commandId }, PacketId.DiscardItemRequest);
        return await WaitForAsync<DiscardItemResponse>(PacketId.DiscardItemResponse, response => response.CommandId == commandId);
    }

    public Task SendRankingAsync(RankingBoard board, bool snapshot)
        => SendAsync(new RankingRequest { Board = (byte)board, Snapshot = snapshot, Offset = 0, Count = 10 }, PacketId.RankingRequest);

    public Task<RankingResponse> WaitForRankingAsync() => WaitForAsync<RankingResponse>(PacketId.RankingResponse, _ => true);

    public async Task<ShopCommandResponse> ShopAsync(ShopCommand command, int itemCode, long characterItemId, int quantity)
    {
        var commandId = Guid.NewGuid().ToString("N");
        var origin = await VisitServiceAsync(101);
        await SendAsync(new ShopCommandRequest
        {
            CommandId = commandId, Command = (byte)command, ItemCode = itemCode,
            CharacterItemId = characterItemId, Quantity = quantity, ServiceId = 101,
        }, PacketId.ShopCommandRequest);
        var response = await WaitForAsync<ShopCommandResponse>(PacketId.ShopCommandResponse, response => response.CommandId == commandId);
        await MoveToPointAsync(origin.X, origin.Y);
        return response;
    }

    public Task SendTradeAsync(TradeCommand command, string target, long characterItemId, long gold)
        => SendAsync(new TradeCommandRequest
        {
            Command = (byte)command, Target = target, CharacterItemId = characterItemId, Gold = gold
        }, PacketId.TradeCommandRequest);

    public Task<TradeStateNotice> WaitForTradeAsync(Func<TradeStateNotice, bool> match)
        => WaitForAsync(PacketId.TradeStateNotice, match);
}
