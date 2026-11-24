using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace DBWorkerServer;

/// <summary>
/// Field가 아이템을 DB 응답 전에 가방에 넣는 데 필요한 두 가지를 내준다.
///   * 아이템 정의 — 가격·칸·스택 상한·레벨 제한을 Field가 먼저 판정한다.
///   * 아이템 번호 구간 — 새 아이템에 붙일 번호를 Field가 미리 갖고 있다(<see cref="ItemIdSequence"/>).
/// </summary>
public sealed class ItemRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<ItemRepository>? logger = null, DbWorkerMetrics? metrics = null)
{
    /// <summary>한 번에 내주는 번호 수의 상한. Field가 실수로 큰 값을 보내도 일련번호를 한꺼번에 태우지 않게 한다.</summary>
    public const int MaxReserveCount = 10_000;

    private readonly ILogger _logger = logger ?? NullLogger<ItemRepository>.Instance;

    public async Task<CharacterServiceResponse<ItemCatalogData>> CatalogAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            using var db = connections.CreateQueryFactory(connection);
            var items = (await db.Query("Item")
                .WhereIn("Type", CharacterRepository.InventoryTypes)
                .Select("Code", "Type", "Name", "ImageNumber", "LimitLevel", "Rarity", "Attack", "Defence", "MaxStack", "Price", "Tradable")
                .GetAsync<ItemRow>()).Select(row => new ItemMasterData
                {
                    Code = row.Code,
                    Type = row.Type,
                    Name = row.Name,
                    Slot = CharacterRepository.SlotOf(row.Type) ?? EquipmentItemData.NoSlot,
                    ImageNumber = row.ImageNumber,
                    LimitLevel = row.LimitLevel,
                    Rarity = row.Rarity,
                    Attack = row.Attack,
                    Defence = row.Defence,
                    MaxStack = Math.Max(1, row.MaxStack),
                    Price = row.Price,
                    Tradable = row.Tradable == 1,
                }).ToList();

            return new() { Result = 0, Data = new ItemCatalogData { Items = items, InventoryCapacity = options.InventoryCapacity } };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return DatabaseFailure<ItemCatalogData>(exception, "Catalog");
        }
    }

    public async Task<CharacterServiceResponse<ItemIdBlockData>> ReserveAsync(ItemIdReserveRequest request, CancellationToken token)
    {
        if (request.Count is < 1 or > MaxReserveCount)
        {
            return new() { Result = (int)CharacterServiceResult.InvalidRequest };
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var first = await ItemIdSequence.ReserveAsync(connection, transaction, dialect, options.WorldId, request.Count, token);
            await transaction.CommitAsync(token);
            return new() { Result = 0, Data = new ItemIdBlockData { First = first, Count = request.Count } };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return DatabaseFailure<ItemIdBlockData>(exception, "Reserve");
        }
    }

    private CharacterServiceResponse<T> DatabaseFailure<T>(Exception exception, string operation)
    {
        var kind = dialect.Classify(exception);
        metrics?.DatabaseError("item", kind);
        if (LogThrottle.Shared.TryPass($"db:ItemRepository:{operation}:{kind}", out var suppressed))
        {
            _logger.LogError(exception, "[ItemRepository.{Operation}] Database exception. Kind: {Kind} Suppressed: {Suppressed}",
                operation, kind, suppressed);
        }

        return new() { Result = (int)CharacterServiceResult.DatabaseFailure };
    }

    private sealed class ItemRow
    {
        public int Code { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int ImageNumber { get; set; }
        public int LimitLevel { get; set; }
        public int Rarity { get; set; }
        public int Attack { get; set; }
        public int Defence { get; set; }
        public int MaxStack { get; set; }
        public int Price { get; set; }
        public int Tradable { get; set; }
    }
}
