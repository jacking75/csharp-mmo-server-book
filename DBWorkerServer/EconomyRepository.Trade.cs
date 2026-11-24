using System.Data.Common;

using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

// ---- 거래 -----------------------------------------------------------------------------------
public sealed partial class EconomyRepository
{
    public Task<CharacterServiceResponse<object>> TradeSettleAsync(TradeSettleRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => TradeSettleAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> TradeSettleAttemptAsync(TradeSettleRequestData request, CancellationToken token)
    {
        if (!ValidTradeRequest(request))
        {
            return Fail<object>(EconomyResult.InvalidRequest, request.CommandId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "trade", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "trade", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.Unavailable, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var (leftGold, rightGold) = await LockTradeGoldAsync(connection, transaction, request, now, token);
            if (leftGold is null || rightGold is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.Unavailable, request.CommandId);
            }

            if (!await TradeSideOwnsAsync(connection, transaction,
                    request.LeftCharacterId, request.LeftCharacterItemId, request.LeftGold, leftGold.Value, token)
                || !await TradeSideOwnsAsync(connection, transaction,
                    request.RightCharacterId, request.RightCharacterItemId, request.RightGold, rightGold.Value, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.NotFound, request.CommandId);
            }

            if (!GoldMath.TryAdd(leftGold.Value - request.LeftGold, request.RightGold, out var leftAfter)
                || !GoldMath.TryAdd(rightGold.Value - request.RightGold, request.LeftGold, out var rightAfter))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.GoldLimit, request.CommandId);
            }

            // 소유권을 서로 옮긴다. 아이템 행을 지우고 새로 만들지 않는 것이 중요하다 —
            // 새로 만들면 그 순간 세상에 같은 아이템이 둘이 되고, 중간에 실패하면 둘 다 남는다.
            if (!await ApplyTradeSideAsync(connection, transaction,
                    request.LeftCharacterId, request.RightCharacterId, request.LeftCharacterItemId, leftAfter, token)
                || !await ApplyTradeSideAsync(connection, transaction,
                    request.RightCharacterId, request.LeftCharacterId, request.RightCharacterItemId, rightAfter, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(EconomyResult.NotFound, request.CommandId);
            }

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            LogTrade(request, now);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(TradeSettleAsync), request.CommandId);
        }
    }

    private static bool ValidTradeRequest(TradeSettleRequestData request)
        => ValidId(request.CommandId) && request.LeftCharacterId > 0 && request.RightCharacterId > 0
            && request.LeftCharacterId != request.RightCharacterId && request.LeftGold >= 0 && request.RightGold >= 0
            && ValidOwner(request.LeftOwnerId) && request.LeftOwnerEpoch > 0
            && ValidOwner(request.RightOwnerId) && request.RightOwnerEpoch > 0;

    /// <summary>
    /// 두 캐릭터를 CharacterId 오름차순으로 먼저 잠그면서 writer lease(주인·epoch·시한)를 확인한다.
    /// 어느 쪽이 신청했든 같은 두 캐릭터는 같은 순서로 잠기므로 겹친 두 정산은 교착이 아니라 줄을 선다.
    /// 잠금 읽기(FOR UPDATE)라 격리 수준을 낮춰도 읽은 골드가 쓰기 전까지 바뀌지 않는다(Serializable 하나에 기대지 않는다).
    /// </summary>
    private async Task<(long? LeftGold, long? RightGold)> LockTradeGoldAsync(DbConnection connection, DbTransaction transaction,
        TradeSettleRequestData request, long now, CancellationToken token)
    {
        long? leftGold, rightGold;
        if (request.LeftCharacterId < request.RightCharacterId)
        {
            leftGold = await OwnedGoldAsync(
                connection, transaction, request.LeftCharacterId, request.LeftOwnerId, request.LeftOwnerEpoch, now, token);
            rightGold = await OwnedGoldAsync(
                connection, transaction, request.RightCharacterId, request.RightOwnerId, request.RightOwnerEpoch, now, token);
        }
        else
        {
            rightGold = await OwnedGoldAsync(
                connection, transaction, request.RightCharacterId, request.RightOwnerId, request.RightOwnerEpoch, now, token);
            leftGold = await OwnedGoldAsync(
                connection, transaction, request.LeftCharacterId, request.LeftOwnerId, request.LeftOwnerEpoch, now, token);
        }

        return (leftGold, rightGold);
    }

    /// <summary>
    /// 거래 한쪽이 내놓겠다는 것이 실제로 그의 것인지 확인한다. 골드는 잠금 읽기로 얻은 현재 골드(<paramref name="ownedGold"/>)와 비교한다.
    /// 아이템을 내놓지 않으면 아이템 확인은 건너뛴다. 조건이 하나라도 어긋나면 false다.
    /// </summary>
    private async Task<bool> TradeSideOwnsAsync(DbConnection connection, DbTransaction transaction, long characterId, long characterItemId,
        long offeredGold, long ownedGold, CancellationToken token)
    {
        if (ownedGold < offeredGold)
        {
            return false;
        }

        if (characterItemId <= 0)
        {
            return true;
        }

        // 내놓은 아이템이 본인 것이고, 정상 상태이며, 장착 중이 아니고, 귀속(Tradable=0)이 아니어야 한다.
        var code = await ScalarAsync(connection, transaction,
            "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", characterItemId), ("@id", characterId));
        if (code is null)
        {
            return false;
        }

        if (await ScalarAsync(connection, transaction,
                "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", characterId), ("@item", characterItemId)) is not null)
        {
            return false;
        }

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
            if (moved != 1)
            {
                return false;
            }
        }

        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", gold), ("@id", characterId));
        return true;
    }

    private void LogTrade(TradeSettleRequestData request, long now)
    {
        gameLog?.Enqueue(
        [
            new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange,
                OccurredAtUnixMs = now,
                WorldId = options.WorldId,
                CharacterId = request.LeftCharacterId,
                IntA = request.RightGold - request.LeftGold,
                Detail = "trade",
            },
            new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange,
                OccurredAtUnixMs = now,
                WorldId = options.WorldId,
                CharacterId = request.RightCharacterId,
                IntA = request.LeftGold - request.RightGold,
                Detail = "trade",
            },
        ]);
        _logger.LogInformation("Trade settled. Left={Left} Right={Right} Command={CommandId}",
            request.LeftCharacterId, request.RightCharacterId, request.CommandId);
    }
}
