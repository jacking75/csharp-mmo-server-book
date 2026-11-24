using System.Data.Common;

using Microsoft.Extensions.Logging.Abstractions;

using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

/// <summary>
/// 재화가 오가는 곳 — 상점, 우편, 거래.
///
/// 세 기능이 한 클래스에 있는 이유는 지켜야 할 규칙이 같기 때문이다.
///   1. 값은 서버가 정한다. 가격은 <c>Item.Price</c>에서 읽고 클라이언트가 보낸 숫자는 쓰지 않는다.
///   2. 한 트랜잭션이다. 골드와 아이템이 따로 커밋되면 그 사이가 곧 복사·소실이다.
///   3. 멱등하다. 같은 CommandId 로 두 번 들어와도 한 번만 반영된다 —
///      네트워크가 끊겨 재시도하는 것과 두 번 사려는 것을 서버는 구분할 수 없다.
/// </summary>
public sealed partial class EconomyRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<EconomyRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
{
    private const string RepositoryName = "economy";

    private readonly ILogger _logger = logger ?? NullLogger<EconomyRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "CompletedAtUnixMs", "CharacterEquipment", "ExpiresAtUnixMs", "ClaimedAtUnixMs", "CharacterItemId",
        "OperationReceipt", "ItemQuantity", "SentAtUnixMs", "CharacterItem", "SenderName", "PayloadHash",
        "ResponseJson", "CharacterId", "CharacterRuntime", "Character", "RequestId", "Operation", "Tradable", "Quantity",
        "LeaseExpiresAtUnixMs", "OwnerEpoch", "OwnerId", "IsDelete", "MaxStack", "ItemCode", "MailId", "Status", "Price", "Title",
        "Body", "Gold", "Mail", "Item", "Code", "Slot", "Name", "Type", "ImageNumber", "LimitLevel", "Attack", "Defence", "Rarity"
    ];

    // ---- 상점 -------------------------------------------------------------------------------

    public Task<CharacterServiceResponse<ShopResultData>> ShopAsync(ShopCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => ShopAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<ShopResultData>> ShopAttemptAsync(ShopCommandRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0
            || !Enum.IsDefined((ShopCommand)request.Command) || request.Quantity is < 1 or > 100)
        {
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        }

        var service = TownService.Find(request.ServiceId);
        if (service is null || service.GivesQuests)
        {
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        }

        try
        {
            if ((ShopCommand)request.Command == ShopCommand.List)
            {
                return await ListShopAsync(service, request, token);
            }

            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "shop", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "shop", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var gold = await OwnedGoldAsync(connection, transaction, request.CharacterId, request.OwnerId, request.OwnerEpoch, now, token);
            if (gold is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId);
            }

            var result = (ShopCommand)request.Command == ShopCommand.Buy
                ? await BuyAsync(connection, transaction, request, gold.Value, token)
                : await SellAsync(connection, transaction, request, gold.Value, token);
            if (result.Result != 0)
            {
                await transaction.RollbackAsync(token);
                return result;
            }

            await CompleteReceiptAsync(connection, transaction, request.CommandId, result, token);
            await transaction.CommitAsync(token);

            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange,
                OccurredAtUnixMs = now,
                WorldId = options.WorldId,
                CharacterId = request.CharacterId,
                IntA = result.Data!.Gold - gold.Value,
                IntB = result.Data.Gold,
                Detail = (ShopCommand)request.Command == ShopCommand.Buy ? "shop_buy" : "shop_sell",
            });
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<ShopResultData>(exception, nameof(ShopAsync), request.CommandId);
        }
    }

    /// <summary>상점 목록. 이 상점이 파는 물건만 살 수 있게 표시한다.</summary>
    private async Task<CharacterServiceResponse<ShopResultData>> ListShopAsync(TownService service, ShopCommandRequestData request,
        CancellationToken token)
    {
        await using var master = await connections.OpenReadAsync("Master", token);
        var entries = new List<ShopEntry>();
        await ReadAsync(master, null,
            "SELECT Code,Name,Type,ImageNumber,Price,LimitLevel,Attack,Defence,Rarity FROM Item"
            + " WHERE Tradable=1 AND Price>0 ORDER BY Code", token,
            reader => entries.Add(new ShopEntry
            {
                Code = Convert.ToInt32(reader.GetValue(0)),
                Name = reader.GetString(1),
                Type = reader.GetString(2),
                ResourceVariant = Convert.ToInt32(reader.GetValue(3)),
                Price = Convert.ToInt32(reader.GetValue(4)),
                LimitLevel = Convert.ToInt32(reader.GetValue(5)),
                Attack = Convert.ToInt32(reader.GetValue(6)),
                Defence = Convert.ToInt32(reader.GetValue(7)),
                Rarity = Convert.ToInt32(reader.GetValue(8)),
                CanBuy = service.Stock.Contains(Convert.ToInt32(reader.GetValue(0))),
            }));
        return Ok(new ShopResultData { Entries = [.. entries] }, request.CommandId);
    }

    private async Task<CharacterServiceResponse<ShopResultData>> BuyAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (TownService.Find(request.ServiceId)?.Stock.Contains(request.ItemCode) != true)
        {
            return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);
        }

        var item = await ItemAsync(request.ItemCode, token);
        if (item is null)
        {
            return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
        }

        var (price, tradable, maxStack) = item.Value;
        // 가격이 0인 아이템은 상점에서 팔지 않는다. 0원 구매를 허용하면 골드 없이 무한히 얻는 통로가 된다.
        if (price <= 0 || !tradable)
        {
            return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);
        }

        var cost = ShopPrice.BuyCost(price, request.Quantity);
        if (gold < cost)
        {
            return Fail<ShopResultData>(EconomyResult.NotEnoughGold, request.CommandId);
        }

        var owned = await InventoryCountAsync(connection, transaction, request.CharacterId, token);
        var slots = ShopPrice.Slots(request.Quantity, maxStack);
        if (owned + slots > options.InventoryCapacity)
        {
            return Fail<ShopResultData>(EconomyResult.InventoryFull, request.CommandId);
        }

        // 새 칸의 번호는 Field가 정했다(구매를 메모리에 먼저 반영하며 붙였다). 이 월드가 내준 번호이고 칸 수와 맞아야 받는다.
        if (request.NewItemIds.Count != slots || request.NewItemIds.Distinct().Count() != slots
            || !await ItemIdSequence.IssuedAsync(connection, transaction, dialect, options.WorldId, request.NewItemIds, token))
        {
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        }

        await InsertItemStacksAsync(connection, transaction, request.CharacterId, request.ItemCode, request.Quantity, maxStack,
            request.NewItemIds, token);

        var left = gold - cost;
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = request.ItemCode, Quantity = request.Quantity }, request.CommandId);
    }

    private async Task<CharacterServiceResponse<ShopResultData>> SellAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (request.CharacterItemId <= 0)
        {
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        }

        // 장착 중인 아이템은 팔 수 없다. 먼저 벗어야 한다 — 장착 상태로 사라지면 장비 슬롯이 없는 아이템을 가리킨다.
        if (await ScalarAsync(connection, transaction,
                "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", request.CharacterId), ("@item", request.CharacterItemId)) is not null)
        {
            return Fail<ShopResultData>(EconomyResult.Equipped, request.CommandId);
        }

        int code;
        int quantity;
        await using (var command = Command(connection, transaction,
            "SELECT Code,Quantity FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0"))
        {
            Add(command, "@item", request.CharacterItemId);
            Add(command, "@id", request.CharacterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token))
            {
                return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
            }

            code = Convert.ToInt32(reader.GetValue(0));
            quantity = Convert.ToInt32(reader.GetValue(1));
        }

        var item = await ItemAsync(code, token);
        if (item is null || !item.Value.Tradable)
        {
            return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);
        }

        // Status=3 이 "팔았음"이다. 지우지 않는 이유는 버리기(Status=2)와 같다 — 이력이 남아야 CS에 답할 수 있다.
        var rows = await ExecuteAsync(connection, transaction,
            "UPDATE CharacterItem SET Status=3 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", request.CharacterItemId), ("@id", request.CharacterId));
        if (rows != 1)
        {
            return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
        }

        var earned = ShopPrice.SellEarning(item.Value.Price, quantity);
        if (!GoldMath.TryAdd(gold, earned, out var left))
        {
            return Fail<ShopResultData>(EconomyResult.GoldLimit, request.CommandId);
        }

        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = code, Quantity = quantity }, request.CommandId);
    }

    // ---- 공통 -------------------------------------------------------------------------------

    /// <summary>writer lease를 쥔 소유자에게만 현재 골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<long?> OwnedGoldAsync(DbConnection connection, DbTransaction transaction, long characterId, string ownerId,
        long ownerEpoch, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId);
        Add(command, "@owner", ownerId);
        Add(command, "@epoch", ownerEpoch);
        Add(command, "@now", now);

        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? Convert.ToInt64(reader.GetValue(0)) : null;
    }

    private async Task<(int Price, bool Tradable, int MaxStack)?> ItemAsync(int code, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        await using var command = Command(connection, null, "SELECT Price,Tradable,MaxStack FROM Item WHERE Code=@code");
        Add(command, "@code", code);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)) == 1,
            Math.Max(1, Convert.ToInt32(reader.GetValue(2))));
    }

    private async Task<int> InventoryCountAsync(DbConnection connection, DbTransaction transaction, long characterId,
        CancellationToken token)
        => Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", characterId)));

    /// <summary>수량을 스택 상한 단위로 나눠 아이템 행을 넣는다. <paramref name="itemIds"/>는 칸마다 하나씩, 칸 수만큼 있다.</summary>
    private async Task InsertItemStacksAsync(DbConnection connection, DbTransaction transaction, long characterId, int itemCode,
        int totalQuantity, int maxStack, IReadOnlyList<long> itemIds, CancellationToken token)
    {
        var slot = 0;
        for (var remaining = totalQuantity; remaining > 0; slot++)
        {
            var quantity = Math.Min(remaining, maxStack);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterItem (CharacterItemId,CharacterId,Code,Quantity) VALUES (@item,@id,@code,@quantity)", token,
                ("@item", itemIds[slot]), ("@id", characterId), ("@code", itemCode), ("@quantity", quantity));
            remaining -= quantity;
        }
    }
}
