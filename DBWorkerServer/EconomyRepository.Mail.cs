using System.Data.Common;

using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

// ---- 우편 -----------------------------------------------------------------------------------
public sealed partial class EconomyRepository
{
    public async Task<CharacterServiceResponse<MailListData>> MailListAsync(MailListRequestData request, CancellationToken token)
    {
        if (request.CharacterId <= 0)
        {
            return Fail<MailListData>(EconomyResult.InvalidRequest);
        }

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<MailListData>(exception, nameof(MailListAsync));
        }
    }

    public Task<CharacterServiceResponse<object>> MailSendAsync(MailSendRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => MailSendAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> MailSendAttemptAsync(MailSendRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.ExpiresInDays is < 1 or > 365
            || request.Gold < 0 || request.ItemQuantity < 0)
        {
            return Fail<object>(EconomyResult.InvalidRequest, request.CommandId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "mail-send", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "mail-send", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.Unavailable, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            if (await ScalarAsync(connection, transaction, "SELECT CharacterId FROM Character WHERE CharacterId=@id AND IsDelete=0", token,
                    ("@id", request.CharacterId)) is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.NotFound, request.CommandId);
            }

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(MailSendAsync), request.CommandId);
        }
    }

    public Task<CharacterServiceResponse<ShopResultData>> MailClaimAsync(MailClaimRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => MailClaimAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<ShopResultData>> MailClaimAttemptAsync(MailClaimRequestData request,
        CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.MailId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0)
        {
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "mail-claim", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "mail-claim", payloadHash, token))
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

            var mail = await ReadMailOrRollbackAsync(connection, transaction, request, now, token);
            if (mail is null)
            {
                return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId);
            }

            if (mail.ClaimedAt != 0)
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId);
            }

            if (mail.ExpiresAt <= now)
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.Expired, request.CommandId);
            }

            if (mail.ItemCode > 0 && mail.ItemQuantity > 0)
            {
                var itemResult = await InsertMailItemAsync(
                    connection, transaction, request.CharacterId, mail.ItemCode, mail.ItemQuantity, token);
                if (itemResult != EconomyResult.None)
                {
                    await transaction.RollbackAsync(token);
                    return Fail<ShopResultData>(itemResult, request.CommandId);
                }
            }

            // 수령 표시를 조건부로 건다. 두 요청이 같은 우편을 동시에 열어도 여기서 하나만 통과한다.
            var claimed = await ExecuteAsync(connection, transaction,
                "UPDATE Mail SET ClaimedAtUnixMs=@now WHERE MailId=@mail AND ClaimedAtUnixMs=0", token,
                ("@now", now), ("@mail", request.MailId));
            if (claimed != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId);
            }

            if (!GoldMath.TryAdd(gold.Value, mail.Gold, out var left))
            {
                await transaction.RollbackAsync(token);
                return Fail<ShopResultData>(EconomyResult.GoldLimit, request.CommandId);
            }

            await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
                ("@gold", left), ("@id", request.CharacterId));

            var response = Ok(
                new ShopResultData { Gold = left, ItemCode = mail.ItemCode, Quantity = mail.ItemQuantity }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            if (mail.ItemCode > 0)
            {
                gameLog?.Enqueue(new GameEventRecord
                {
                    EventType = GameEventType.ItemGain,
                    OccurredAtUnixMs = now,
                    WorldId = options.WorldId,
                    CharacterId = request.CharacterId,
                    IntA = mail.ItemCode,
                    IntB = mail.ItemQuantity,
                    Detail = "mail",
                });
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<ShopResultData>(exception, nameof(MailClaimAsync), request.CommandId);
        }
    }

    /// <summary>
    /// 수령할 우편을 잠금 읽기로 읽는다. 우편이 없으면 읽기 도중에 트랜잭션을 되돌리고 null을 돌려준다.
    /// </summary>
    private async Task<ClaimableMail?> ReadMailOrRollbackAsync(DbConnection connection, DbTransaction transaction,
        MailClaimRequestData request, long now, CancellationToken token)
    {
        var lockClause = dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE";
        await using var command = Command(connection, transaction,
            "SELECT ItemCode,ItemQuantity,Gold,ClaimedAtUnixMs,ExpiresAtUnixMs FROM Mail WHERE MailId=@mail AND CharacterId=@id"
            + lockClause);
        Add(command, "@mail", request.MailId);
        Add(command, "@id", request.CharacterId);
        Add(command, "@now", now);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            await transaction.RollbackAsync(token);
            return null;
        }

        return new ClaimableMail(
            ItemCode: Convert.ToInt32(reader.GetValue(0)),
            ItemQuantity: Convert.ToInt32(reader.GetValue(1)),
            Gold: Convert.ToInt64(reader.GetValue(2)),
            ClaimedAt: Convert.ToInt64(reader.GetValue(3)),
            ExpiresAt: Convert.ToInt64(reader.GetValue(4)));
    }

    /// <summary>우편에 붙은 아이템을 인벤토리에 넣는다. 넣지 못하면 그 이유를, 넣었으면 <see cref="EconomyResult.None"/>을 돌려준다.</summary>
    private async Task<EconomyResult> InsertMailItemAsync(DbConnection connection, DbTransaction transaction,
        long characterId, int itemCode, int itemQuantity, CancellationToken token)
    {
        var item = await ItemAsync(itemCode, token);
        if (item is null)
        {
            return EconomyResult.NotFound;
        }

        var owned = await InventoryCountAsync(connection, transaction, characterId, token);
        var slots = ShopPrice.Slots(itemQuantity, item.Value.MaxStack);
        if (owned + slots > options.InventoryCapacity)
        {
            return EconomyResult.InventoryFull;
        }

        var first = await ItemIdSequence.ReserveAsync(connection, transaction, dialect, options.WorldId, slots, token);
        await InsertItemStacksAsync(connection, transaction, characterId, itemCode, itemQuantity, item.Value.MaxStack,
            [.. Enumerable.Range(0, slots).Select(offset => first + offset)], token);
        return EconomyResult.None;
    }

    private sealed record ClaimableMail(int ItemCode, int ItemQuantity, long Gold, long ClaimedAt, long ExpiresAt);
}
