using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

/// <summary>
/// 재화가 오가는 곳 — 상점, 우편, 거래.
///
/// 세 기능이 한 파일에 있는 이유는 지켜야 할 규칙이 같기 때문이다.
///   1. 값은 서버가 정한다. 가격은 <c>Item.Price</c>에서 읽고 클라이언트가 보낸 숫자는 쓰지 않는다.
///   2. 한 트랜잭션이다. 골드와 아이템이 따로 커밋되면 그 사이가 곧 복사·소실이다.
///   3. 멱등하다. 같은 CommandId 로 두 번 들어와도 한 번만 반영된다 —
///      네트워크가 끊겨 재시도하는 것과 두 번 사려는 것을 서버는 구분할 수 없다.
/// </summary>
public sealed class EconomyRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<EconomyRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
{
    private const string RepositoryName = "economy";

    /// <summary>판매가는 구매가의 이 비율이다(천분율). 사고파는 것을 반복해 골드를 늘리지 못하게 한다.</summary>
    private const int SellPermille = 500;

    private readonly ILogger _logger = logger ?? NullLogger<EconomyRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "CompletedAtUnixMs", "CharacterEquipment", "ExpiresAtUnixMs", "ClaimedAtUnixMs", "CharacterItemId",
        "OperationReceipt", "ItemQuantity", "SentAtUnixMs", "CharacterItem", "SenderName", "PayloadHash",
        "ResponseJson", "CharacterId", "CharacterRuntime", "Character", "RequestId", "Operation", "Tradable", "Quantity",
        "LeaseExpiresAtUnixMs", "OwnerEpoch", "OwnerId", "IsDelete", "MaxStack", "ItemCode", "MailId", "Status", "Price", "Title", "Body", "Gold", "Mail",
        "Item", "Code", "Slot", "Name", "Type", "ImageNumber", "LimitLevel", "Attack", "Defence", "Rarity"
    ];

    // ---- 상점 -------------------------------------------------------------------------------

    public Task<CharacterServiceResponse<ShopResultData>> ShopAsync(ShopCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => ShopAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<ShopResultData>> ShopAttemptAsync(ShopCommandRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0
            || !Enum.IsDefined((ShopCommand)request.Command) || request.Quantity is < 1 or > 100)
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);

        var service = TownService.Find(request.ServiceId);
        if (service is null || service.GivesQuests) return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        try
        {
            if ((ShopCommand)request.Command == ShopCommand.List)
            {
                await using var master = await connections.OpenReadAsync("Master", token);
                var entries = new List<ShopEntry>();
                await ReadAsync(master, null,
                    "SELECT Code,Name,Type,ImageNumber,Price,LimitLevel,Attack,Defence,Rarity FROM Item WHERE Tradable=1 AND Price>0 ORDER BY Code", token,
                    reader => entries.Add(new ShopEntry
                    {
                        Code = Convert.ToInt32(reader.GetValue(0)), Name = reader.GetString(1), Type = reader.GetString(2),
                        ResourceVariant = Convert.ToInt32(reader.GetValue(3)), Price = Convert.ToInt32(reader.GetValue(4)),
                        LimitLevel = Convert.ToInt32(reader.GetValue(5)), Attack = Convert.ToInt32(reader.GetValue(6)),
                        Defence = Convert.ToInt32(reader.GetValue(7)), Rarity = Convert.ToInt32(reader.GetValue(8)),
                        CanBuy = service.Stock.Contains(Convert.ToInt32(reader.GetValue(0))),
                    }));
                return Ok(new ShopResultData { Entries = [.. entries] }, request.CommandId);
            }
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "shop", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "shop", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var gold = await OwnedGoldAsync(connection, transaction, request.CharacterId, request.OwnerId, request.OwnerEpoch, now, token);
            if (gold is null) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            var result = (ShopCommand)request.Command == ShopCommand.Buy
                ? await BuyAsync(connection, transaction, request, gold.Value, token)
                : await SellAsync(connection, transaction, request, gold.Value, token);
            if (result.Result != 0) { await transaction.RollbackAsync(token); return result; }

            await CompleteReceiptAsync(connection, transaction, request.CommandId, result, token);
            await transaction.CommitAsync(token);
            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = result.Data!.Gold - gold.Value, IntB = result.Data.Gold,
                Detail = (ShopCommand)request.Command == ShopCommand.Buy ? "shop_buy" : "shop_sell",
            });
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<ShopResultData>(exception, nameof(ShopAsync), request.CommandId); }
    }

    private async Task<CharacterServiceResponse<ShopResultData>> BuyAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (TownService.Find(request.ServiceId)?.Stock.Contains(request.ItemCode) != true)
            return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);
        var item = await ItemAsync(request.ItemCode, token);
        if (item is null) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
        var (price, tradable, maxStack) = item.Value;
        // 가격이 0인 아이템은 상점에서 팔지 않는다. 0원 구매를 허용하면 골드 없이 무한히 얻는 통로가 된다.
        if (price <= 0 || !tradable) return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);

        var cost = (long)price * request.Quantity;
        if (gold < cost) return Fail<ShopResultData>(EconomyResult.NotEnoughGold, request.CommandId);

        var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
        var slots = (request.Quantity + maxStack - 1) / maxStack;
        if (owned + slots > options.InventoryCapacity) return Fail<ShopResultData>(EconomyResult.InventoryFull, request.CommandId);

        for (var remaining = request.Quantity; remaining > 0;)
        {
            var quantity = Math.Min(remaining, maxStack);
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                ("@id", request.CharacterId), ("@code", request.ItemCode), ("@quantity", quantity));
            remaining -= quantity;
        }

        var left = gold - cost;
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = request.ItemCode, Quantity = request.Quantity }, request.CommandId);
    }

    private async Task<CharacterServiceResponse<ShopResultData>> SellAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (request.CharacterItemId <= 0) return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        // 장착 중인 아이템은 팔 수 없다. 먼저 벗어야 한다 — 장착 상태로 사라지면 장비 슬롯이 없는 아이템을 가리킨다.
        if (await ScalarAsync(connection, transaction, "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", request.CharacterId), ("@item", request.CharacterItemId)) is not null)
            return Fail<ShopResultData>(EconomyResult.Equipped, request.CommandId);

        int code;
        int quantity;
        await using (var command = Command(connection, transaction,
            "SELECT Code,Quantity FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0"))
        {
            Add(command, "@item", request.CharacterItemId);
            Add(command, "@id", request.CharacterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
            code = Convert.ToInt32(reader.GetValue(0));
            quantity = Convert.ToInt32(reader.GetValue(1));
        }

        var item = await ItemAsync(code, token);
        if (item is null || !item.Value.Tradable) return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);

        // Status=3 이 "팔았음"이다. 지우지 않는 이유는 버리기(Status=2)와 같다 — 이력이 남아야 CS에 답할 수 있다.
        var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET Status=3 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", request.CharacterItemId), ("@id", request.CharacterId));
        if (rows != 1) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);

        var earned = (long)item.Value.Price * quantity * SellPermille / 1000;
        if (!GoldMath.TryAdd(gold, earned, out var left)) return Fail<ShopResultData>(EconomyResult.GoldLimit, request.CommandId);
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = code, Quantity = quantity }, request.CommandId);
    }

    // ---- 우편 -------------------------------------------------------------------------------

    public async Task<CharacterServiceResponse<MailListData>> MailListAsync(MailListRequestData request, CancellationToken token)
    {
        if (request.CharacterId <= 0) return Fail<MailListData>(EconomyResult.InvalidRequest);
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, null, token);
            var data = new MailListData();
            await ReadAsync(connection, null,
                "SELECT MailId,SenderName,Title,Body,ItemCode,ItemQuantity,Gold,SentAtUnixMs,ExpiresAtUnixMs FROM Mail"
                + " WHERE CharacterId=@id AND ClaimedAtUnixMs=0 AND ExpiresAtUnixMs>@now ORDER BY MailId DESC", token,
                reader => data.Mails.Add(new MailEntryData
                {
                    MailId = Convert.ToInt64(reader.GetValue(0)),
                    SenderName = reader.GetString(1),
                    Title = reader.GetString(2),
                    Body = reader.GetString(3),
                    ItemCode = Convert.ToInt32(reader.GetValue(4)),
                    ItemQuantity = Convert.ToInt32(reader.GetValue(5)),
                    Gold = Convert.ToInt64(reader.GetValue(6)),
                    SentAtUnixMs = Convert.ToInt64(reader.GetValue(7)),
                    ExpiresAtUnixMs = Convert.ToInt64(reader.GetValue(8)),
                }), ("@id", request.CharacterId), ("@now", now));
            return Ok(data);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<MailListData>(exception, nameof(MailListAsync)); }
    }

    public Task<CharacterServiceResponse<object>> MailSendAsync(MailSendRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => MailSendAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> MailSendAttemptAsync(MailSendRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.ExpiresInDays is < 1 or > 365
            || request.Gold < 0 || request.ItemQuantity < 0)
            return Fail<object>(EconomyResult.InvalidRequest, request.CommandId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "mail-send", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "mail-send", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.Unavailable, request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            if (await ScalarAsync(connection, transaction, "SELECT CharacterId FROM Character WHERE CharacterId=@id AND IsDelete=0", token,
                    ("@id", request.CharacterId)) is null)
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }

            await ExecuteAsync(connection, transaction,
                "INSERT INTO Mail (CharacterId,SenderName,Title,Body,ItemCode,ItemQuantity,Gold,SentAtUnixMs,ExpiresAtUnixMs)"
                + " VALUES (@id,@sender,@title,@body,@code,@quantity,@gold,@now,@expires)", token,
                ("@id", request.CharacterId), ("@sender", request.SenderName), ("@title", request.Title), ("@body", request.Body),
                ("@code", request.ItemCode), ("@quantity", request.ItemQuantity), ("@gold", request.Gold),
                ("@now", now), ("@expires", now + request.ExpiresInDays * 86_400_000L));

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(MailSendAsync), request.CommandId); }
    }

    public Task<CharacterServiceResponse<ShopResultData>> MailClaimAsync(MailClaimRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => MailClaimAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<ShopResultData>> MailClaimAttemptAsync(MailClaimRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.MailId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0)
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "mail-claim", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "mail-claim", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var gold = await OwnedGoldAsync(connection, transaction, request.CharacterId, request.OwnerId, request.OwnerEpoch, now, token);
            if (gold is null) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            int itemCode;
            int itemQuantity;
            long mailGold;
            var claimedAt = 0L;
            var expiresAt = 0L;
            var lockClause = dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE";
            await using (var command = Command(connection, transaction,
                "SELECT ItemCode,ItemQuantity,Gold,ClaimedAtUnixMs,ExpiresAtUnixMs FROM Mail WHERE MailId=@mail AND CharacterId=@id" + lockClause))
            {
                Add(command, "@mail", request.MailId);
                Add(command, "@id", request.CharacterId);
                Add(command, "@now", now);
                await using var reader = await command.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId); }
                itemCode = Convert.ToInt32(reader.GetValue(0));
                itemQuantity = Convert.ToInt32(reader.GetValue(1));
                mailGold = Convert.ToInt64(reader.GetValue(2));
                claimedAt = Convert.ToInt64(reader.GetValue(3));
                expiresAt = Convert.ToInt64(reader.GetValue(4));
            }
            if (claimedAt != 0) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId); }
            if (expiresAt <= now) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Expired, request.CommandId); }

            if (itemCode > 0 && itemQuantity > 0)
            {
                var item = await ItemAsync(itemCode, token);
                if (item is null) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId); }
                var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
                    "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
                var slots = (itemQuantity + item.Value.MaxStack - 1) / item.Value.MaxStack;
                if (owned + slots > options.InventoryCapacity)
                { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.InventoryFull, request.CommandId); }

                for (var remaining = itemQuantity; remaining > 0;)
                {
                    var quantity = Math.Min(remaining, item.Value.MaxStack);
                    await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                        ("@id", request.CharacterId), ("@code", itemCode), ("@quantity", quantity));
                    remaining -= quantity;
                }
            }

            // 수령 표시를 조건부로 건다. 두 요청이 같은 우편을 동시에 열어도 여기서 하나만 통과한다.
            var claimed = await ExecuteAsync(connection, transaction, "UPDATE Mail SET ClaimedAtUnixMs=@now WHERE MailId=@mail AND ClaimedAtUnixMs=0", token,
                ("@now", now), ("@mail", request.MailId));
            if (claimed != 1) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId); }

            if (!GoldMath.TryAdd(gold.Value, mailGold, out var left))
            { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.GoldLimit, request.CommandId); }
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
                ("@gold", left), ("@id", request.CharacterId));

            var response = Ok(new ShopResultData { Gold = left, ItemCode = itemCode, Quantity = itemQuantity }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            if (itemCode > 0) gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.ItemGain, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = itemCode, IntB = itemQuantity, Detail = "mail",
            });
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<ShopResultData>(exception, nameof(MailClaimAsync), request.CommandId); }
    }

    // ---- 거래 -------------------------------------------------------------------------------

    public Task<CharacterServiceResponse<object>> TradeSettleAsync(TradeSettleRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => TradeSettleAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> TradeSettleAttemptAsync(TradeSettleRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.LeftCharacterId <= 0 || request.RightCharacterId <= 0
            || request.LeftCharacterId == request.RightCharacterId || request.LeftGold < 0 || request.RightGold < 0
            || !ValidOwner(request.LeftOwnerId) || request.LeftOwnerEpoch <= 0 || !ValidOwner(request.RightOwnerId) || request.RightOwnerEpoch <= 0)
            return Fail<object>(EconomyResult.InvalidRequest, request.CommandId);

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "trade", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "trade", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.Unavailable, request.CommandId); }

            // 두 캐릭터를 CharacterId 오름차순으로 먼저 잠그면서 writer lease(주인·epoch·시한)를 확인한다.
            // 어느 쪽이 신청했든 같은 두 캐릭터는 같은 순서로 잠기므로 겹친 두 정산은 교착이 아니라 줄을 선다.
            // 잠금 읽기(FOR UPDATE)라 격리 수준을 낮춰도 읽은 골드가 쓰기 전까지 바뀌지 않는다(Serializable 하나에 기대지 않는다).
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var leftFirst = request.LeftCharacterId < request.RightCharacterId;
            long? leftGold, rightGold;
            if (leftFirst)
            {
                leftGold = await OwnedGoldAsync(connection, transaction, request.LeftCharacterId, request.LeftOwnerId, request.LeftOwnerEpoch, now, token);
                rightGold = await OwnedGoldAsync(connection, transaction, request.RightCharacterId, request.RightOwnerId, request.RightOwnerEpoch, now, token);
            }
            else
            {
                rightGold = await OwnedGoldAsync(connection, transaction, request.RightCharacterId, request.RightOwnerId, request.RightOwnerEpoch, now, token);
                leftGold = await OwnedGoldAsync(connection, transaction, request.LeftCharacterId, request.LeftOwnerId, request.LeftOwnerEpoch, now, token);
            }
            if (leftGold is null || rightGold is null)
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.Unavailable, request.CommandId); }

            if (!await TradeSideOwnsAsync(connection, transaction, request.LeftCharacterId, request.LeftCharacterItemId, request.LeftGold, leftGold.Value, token)
                || !await TradeSideOwnsAsync(connection, transaction, request.RightCharacterId, request.RightCharacterItemId, request.RightGold, rightGold.Value, token))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }

            if (!GoldMath.TryAdd(leftGold.Value - request.LeftGold, request.RightGold, out var leftAfter)
                || !GoldMath.TryAdd(rightGold.Value - request.RightGold, request.LeftGold, out var rightAfter))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.GoldLimit, request.CommandId); }

            // 소유권을 서로 옮긴다. 아이템 행을 지우고 새로 만들지 않는 것이 중요하다 —
            // 새로 만들면 그 순간 세상에 같은 아이템이 둘이 되고, 중간에 실패하면 둘 다 남는다.
            if (!await ApplyTradeSideAsync(connection, transaction, request.LeftCharacterId, request.RightCharacterId, request.LeftCharacterItemId, leftAfter, token)
                || !await ApplyTradeSideAsync(connection, transaction, request.RightCharacterId, request.LeftCharacterId, request.RightCharacterItemId, rightAfter, token))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            gameLog?.Enqueue(
            [
                new GameEventRecord { EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId, CharacterId = request.LeftCharacterId, IntA = request.RightGold - request.LeftGold, Detail = "trade" },
                new GameEventRecord { EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId, CharacterId = request.RightCharacterId, IntA = request.LeftGold - request.RightGold, Detail = "trade" },
            ]);
            _logger.LogInformation("Trade settled. Left={Left} Right={Right} Command={CommandId}",
                request.LeftCharacterId, request.RightCharacterId, request.CommandId);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(TradeSettleAsync), request.CommandId); }
    }

    /// <summary>
    /// 거래 한쪽이 내놓겠다는 것이 실제로 그의 것인지 확인한다. 골드는 잠금 읽기로 얻은 현재 골드(<paramref name="ownedGold"/>)와 비교한다.
    /// 아이템을 내놓지 않으면 아이템 확인은 건너뛴다. 조건이 하나라도 어긋나면 false다.
    /// </summary>
    private async Task<bool> TradeSideOwnsAsync(DbConnection connection, DbTransaction transaction, long characterId, long characterItemId, long offeredGold, long ownedGold, CancellationToken token)
    {
        if (ownedGold < offeredGold) return false;
        if (characterItemId <= 0) return true;

        // 내놓은 아이템이 본인 것이고, 정상 상태이며, 장착 중이 아니고, 귀속(Tradable=0)이 아니어야 한다.
        var code = await ScalarAsync(connection, transaction, "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", characterItemId), ("@id", characterId));
        if (code is null) return false;
        if (await ScalarAsync(connection, transaction, "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", characterId), ("@item", characterItemId)) is not null) return false;
        var item = await ItemAsync(Convert.ToInt32(code), token);
        return item is { Tradable: true };
    }

    /// <summary>
    /// 한쪽의 아이템을 상대에게 넘기고 이 쪽의 새 골드를 쓴다. 아이템 이전은 소유자·상태를 조건으로 건다 —
    /// 앞의 확인과 이 쓰기 사이에 무슨 일이 있었어도 남의 아이템이나 이미 처분된 아이템은 옮기지 못한다.
    /// </summary>
    private async Task<bool> ApplyTradeSideAsync(DbConnection connection, DbTransaction transaction, long characterId,
        long receivingCharacterId, long characterItemId, long gold, CancellationToken token)
    {
        if (characterItemId > 0)
        {
            var moved = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterItem SET CharacterId=@to WHERE CharacterItemId=@item AND CharacterId=@from AND Status=0", token,
                ("@to", receivingCharacterId), ("@item", characterItemId), ("@from", characterId));
            if (moved != 1) return false;
        }

        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", gold), ("@id", characterId));
        return true;
    }

    // ---- 공통 -------------------------------------------------------------------------------

    /// <summary>writer lease를 쥔 소유자에게만 현재 골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<long?> OwnedGoldAsync(DbConnection connection, DbTransaction transaction, long characterId, string ownerId, long ownerEpoch, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId); Add(command, "@owner", ownerId); Add(command, "@epoch", ownerEpoch); Add(command, "@now", now);
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? Convert.ToInt64(reader.GetValue(0)) : null;
    }

    private async Task<(int Price, bool Tradable, int MaxStack)?> ItemAsync(int code, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        await using var command = Command(connection, null, "SELECT Price,Tradable,MaxStack FROM Item WHERE Code=@code");
        Add(command, "@code", code);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)) == 1, Math.Max(1, Convert.ToInt32(reader.GetValue(2))));
    }

    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(EconomyResult.RequestConflict, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,@empty,0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash), ("@empty", string.Empty));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[EconomyRepository.ReserveReceipt] Same CommandId is already in progress. Operation: {Operation}", operation);
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

    private DbCommand Command(DbConnection c, DbTransaction? t, string sql)
    {
        var command = c.CreateCommand();
        command.Transaction = t;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return command;
    }

    private async Task ReadAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, Action<DbDataReader> read, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) read(reader);
    }

    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync(token);
    }

    private async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteScalarAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)EconomyResult.Unavailable || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }

    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:EconomyRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[EconomyRepository.{Operation}] Database exception. Kind: {Kind} CommandId: {CommandId} Suppressed: {Suppressed}", operation, kind, id, suppressed);
        return Fail<T>(EconomyResult.Unavailable, id);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string commandId = "") => new() { Result = 0, Data = data, RequestId = commandId };
    private static CharacterServiceResponse<T> Fail<T>(EconomyResult result, string id = "") => new() { Result = (int)result, RequestId = id };
    private static bool ValidId(string id) => Guid.TryParseExact(id, "N", out _);
    private static bool ValidOwner(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 96;
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
}
