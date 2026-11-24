using SharedProtocol;

var options = EndToEndOptions.Parse(args);
GatewayLink.ServerThumbprint = options.GatewayThumbprint;

using var http = PinnedHttpClient.Create(options.LoginUrl, options.LoginThumbprint, TimeSpan.FromSeconds(10));
var scenario = new EndToEndScenario(options, http);

if (!string.IsNullOrWhiteSpace(options.TicketToConsume))
{
    await scenario.ConsumePreparedTicketAsync();
    return;
}

if (options.QueuePushCheck)
{
    await scenario.VerifyQueuePositionPushAsync();
    return;
}

if (!string.IsNullOrWhiteSpace(options.HandoverReadyFile))
{
    await scenario.VerifyGatewayHandoverAsync();
    return;
}

var createInfo = await scenario.SignUpMainAccountAsync();

if (options.WorldTwoOnly || !string.IsNullOrWhiteSpace(options.WorldTwoTicketFile))
{
    await scenario.RunWorldTwoOnlyAsync(createInfo);
    return;
}

var characterId = await scenario.CreateMainCharactersAsync(createInfo);

if (options.BossOnly)
{
    await scenario.RunBossPlaythroughAsync(characterId);
    return;
}

if (options.ExpansionOnly)
{
    await scenario.VerifyExpansionOnlineAsync(characterId);
    return;
}

if (!string.IsNullOrWhiteSpace(options.DisconnectReadyFile))
{
    await scenario.VerifyActiveSessionDisconnectAsync(characterId);
    return;
}

await scenario.RunFullSuiteAsync(characterId);
