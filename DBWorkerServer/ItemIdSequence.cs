using System.Data.Common;
using SharedPersistence;
using SharedWorld;

namespace DBWorkerServer;

/// <summary>
/// 아이템 번호 발급. 게임 DB의 <c>ItemIdSequence</c> 한 줄에서 구간을 떼어 주고, 월드 번호를 붙여 돌려준다(<see cref="ItemIds"/>).
///
/// 아이템을 넣는 모든 곳이 이 번호를 쓴다. Field는 구간을 미리 받아 두었다가 드롭·구매 아이템에 붙이고,
/// 우편·퀘스트·GM 지급·캐릭터 생성처럼 DBWorker가 직접 넣는 아이템은 넣는 트랜잭션 안에서 받는다.
/// DB의 자동 증가 번호는 더 쓰지 않는다 — 월드마다 1부터 세므로 월드끼리 겹친다.
/// </summary>
internal static class ItemIdSequence
{
    private static readonly string[] SqlIdentifiers = ["ItemIdSequence", "SequenceId", "NextValue"];

    /// <summary>
    /// <paramref name="count"/>개의 번호를 떼어 첫 번호를 돌려준다. 호출자의 트랜잭션 안에서 부른다.
    /// UPDATE가 먼저 행을 잠그므로 두 트랜잭션이 같은 구간을 받는 일은 없다.
    /// </summary>
    public static async Task<long> ReserveAsync(DbConnection connection, DbTransaction transaction, IDatabaseDialect dialect,
        int worldId, int count, CancellationToken token)
    {
        if (!ItemIds.ValidWorld(worldId) || count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), $"World={worldId} Count={count}");
        }

        await using (var update = Command(connection, transaction, dialect,
            "UPDATE ItemIdSequence SET NextValue=NextValue+@count WHERE SequenceId=1"))
        {
            Add(update, "@count", count);
            if (await update.ExecuteNonQueryAsync(token) != 1)
            {
                throw new InvalidOperationException("ItemIdSequence row is missing. Apply migration 0012.");
            }
        }

        var next = await NextValueAsync(connection, transaction, dialect, token);
        if (next - 1 > ItemIds.MaxSequence)
        {
            throw new InvalidOperationException($"Item id sequence of world {worldId} is exhausted.");
        }

        return ItemIds.Compose(worldId, next - count);
    }

    /// <summary>
    /// 이 번호들이 이 월드에서 이미 내준 번호인가. Field가 붙여 보낸 번호를 그대로 넣기 전에 본다 —
    /// 내준 적 없는 번호를 받아 주면 나중에 그 번호를 정상적으로 받아 간 쪽과 겹친다.
    /// </summary>
    public static async Task<bool> IssuedAsync(DbConnection connection, DbTransaction transaction, IDatabaseDialect dialect,
        int worldId, IReadOnlyCollection<long> itemIds, CancellationToken token)
    {
        if (itemIds.Count == 0)
        {
            return true;
        }

        var next = await NextValueAsync(connection, transaction, dialect, token);
        return itemIds.All(id => ItemIds.WorldOf(id) == worldId && ItemIds.SequenceOf(id) >= 1 && ItemIds.SequenceOf(id) < next);
    }

    private static async Task<long> NextValueAsync(DbConnection connection, DbTransaction transaction, IDatabaseDialect dialect,
        CancellationToken token)
    {
        await using var select = Command(connection, transaction, dialect, "SELECT NextValue FROM ItemIdSequence WHERE SequenceId=1");
        return Convert.ToInt64(await select.ExecuteScalarAsync(token)
            ?? throw new InvalidOperationException("ItemIdSequence row is missing. Apply migration 0012."));
    }

    private static DbCommand Command(DbConnection connection, DbTransaction transaction, IDatabaseDialect dialect, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
