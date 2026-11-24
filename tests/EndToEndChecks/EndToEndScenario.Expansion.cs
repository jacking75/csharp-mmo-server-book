using SharedProtocol;
using SharedWorld;

// 확장 콘텐츠: 상점 목록·퀘스트 재생·두 포털·두 보스 시야·거리 밖 서비스 거절·동굴 재입장.
sealed partial class EndToEndScenario
{
    public async Task VerifyExpansionOnlineAsync(long characterId)
    {
        var entered = await EnterWorldOneAsync("Expansion EnterField");
        await using (var session = await OpenPrimaryGatewayAsync(entered))
        {
            await VerifyExpansionShopCatalogAsync(session);
            await VerifyOnlineQuestReplayAsync(session);
            await TravelToBossCaveAsync(session);

            var remote = await session.RequestShopAsync(new ShopCommandRequest
            {
                CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.List, ServiceId = 102, Quantity = 1,
            });
            if (remote.Result != (short)EconomyResult.InvalidRequest)
            {
                throw new InvalidOperationException("Remote town service was accepted.");
            }

            await session.LeaveAsync();
        }

        var reentry = await EnterWorldOneAsync("Expansion reentry");
        await using var restored = await OpenPrimaryGatewayAsync(reentry, expectedMapId: 4);
        await restored.LeaveAsync();
        Console.WriteLine(
            "Expansion online: shop catalog/stock, quest replay, both portals, both boss AOI, range rejection and cave reentry passed.");
    }

    private static async Task VerifyExpansionShopCatalogAsync(GatewaySession session)
    {
        await session.VisitServiceAsync(102);
        var catalog = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.List, ServiceId = 102, Quantity = 1,
        });
        if (catalog.Result != 0 || catalog.Entries.Count(item => item.CanBuy) != TownService.Find(102)!.Stock.Length
            || catalog.Entries.Single(item => item.Code == 2104).Price != 180
            || !catalog.Entries.Any(item => item.Code == 2515 && item.CanBuy && item.Price == 950))
        {
            throw new InvalidOperationException($"Expansion shop catalog failed: {catalog.Result}.");
        }

        var blocked = await session.RequestShopAsync(new ShopCommandRequest
        {
            CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ServiceId = 102, ItemCode = 2507, Quantity = 1,
        });
        if (blocked.Result != (short)EconomyResult.NotTradable)
        {
            throw new InvalidOperationException("Drop-only gear was purchasable online.");
        }
    }

    private static async Task VerifyOnlineQuestReplayAsync(GatewaySession session)
    {
        var questId = Guid.NewGuid().ToString("N");
        await session.SendQuestAsync(QuestCommand.Accept, 1, questId);
        if ((await session.WaitForQuestCommandAsync()).Result != 0)
        {
            throw new InvalidOperationException("Online quest accept failed.");
        }

        await session.SendQuestAsync(QuestCommand.Accept, 1, questId);
        if ((await session.WaitForQuestCommandAsync()).Result != 0)
        {
            throw new InvalidOperationException("Online quest receipt replay failed.");
        }
    }

    private static async Task TravelToBossCaveAsync(GatewaySession session)
    {
        await session.MoveToPointAsync(1504, 864);
        await session.CrossPortalAsync(1, 0, 3);
        Console.WriteLine("Expansion village -> frostmarsh portal passed.");

        await session.MoveToPointAsync(2528, 1824);
        await session.CrossPortalAsync(1, 0, 4);
        Console.WriteLine("Expansion frostmarsh -> cave portal passed.");

        await session.MoveToPointAsync(736, 1184);
        await session.MoveToPointAsync(1984, 1248);
        if (!session.SeenNpcTypes.Contains(4) || !session.SeenNpcTypes.Contains(7))
        {
            throw new InvalidOperationException("Golem/ogre boss spawns did not enter AOI.");
        }
    }
}
