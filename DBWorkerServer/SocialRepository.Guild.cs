using System.Data.Common;

using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 길드 명령: 만들기·가입·탈퇴·추방.
public sealed partial class SocialRepository
{
    private async Task<SocialResult> GuildCreateAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        if (request.Target.Length is < 1 or > 16)
        {
            return SocialResult.InvalidRequest;
        }

        if (await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token,
                ("@id", request.CharacterId)) is not null)
        {
            return SocialResult.AlreadyExists;
        }

        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ExecuteAsync(connection, transaction,
                "INSERT INTO Guild (Name,LeaderCharacterId,CreatedAtUnixMs) VALUES (@name,@id,@now)", token,
                ("@name", request.Target), ("@id", request.CharacterId), ("@now", now));
            var guildId = Convert.ToInt64(await ScalarAsync(connection, transaction,
                "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target)));
            await ExecuteAsync(connection, transaction,
                "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,2,@now)", token,
                ("@id", request.CharacterId), ("@guild", guildId), ("@now", now));
            await transaction.CommitAsync(token);
            return SocialResult.None;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            await transaction.RollbackAsync(token);
            return SocialResult.AlreadyExists;
        }
    }

    private async Task<SocialResult> GuildJoinAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        if (await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token,
                ("@id", request.CharacterId)) is not null)
        {
            return SocialResult.AlreadyExists;
        }

        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target));
        if (guild is null)
        {
            return SocialResult.NotFound;
        }

        var guildId = Convert.ToInt64(guild);

        // 인원을 세고 넣는 것을 한 트랜잭션으로 묶는다. 따로 하면 동시에 가입한 사람들이 같은 수를 보고 모두 들어와 상한을 넘는다.
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var memberCount = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM GuildMember WHERE GuildId=@guild", token, ("@guild", guildId)));
        if (memberCount >= MaxGuildMembers)
        {
            await transaction.RollbackAsync(token);
            return SocialResult.Full;
        }

        await ExecuteAsync(connection, transaction,
            "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,0,@now)", token,
            ("@id", request.CharacterId), ("@guild", guildId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        await transaction.CommitAsync(token);
        return SocialResult.None;
    }

    private async Task<SocialResult> GuildLeaveAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token,
            ("@id", request.CharacterId));
        if (guild is null)
        {
            return SocialResult.NotFound;
        }

        var guildId = Convert.ToInt64(guild);
        var isLeader = await ScalarAsync(connection, null,
            "SELECT GuildId FROM Guild WHERE GuildId=@guild AND LeaderCharacterId=@id", token,
            ("@guild", guildId), ("@id", request.CharacterId)) is not null;

        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        await ExecuteAsync(connection, transaction, "DELETE FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId));
        var remaining = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM GuildMember WHERE GuildId=@guild", token, ("@guild", guildId)));
        if (remaining == 0)
        {
            // 마지막 한 명이 나가면 길드도 사라진다. 빈 길드가 이름만 붙잡고 있으면 그 이름을 아무도 못 쓴다.
            await ExecuteAsync(connection, transaction, "DELETE FROM Guild WHERE GuildId=@guild", token, ("@guild", guildId));
        }
        else if (isLeader)
        {
            // 길드장이 나가면 가장 오래된 길드원이 이어받는다. 주인 없는 길드는 아무도 관리할 수 없다.
            var successor = Convert.ToInt64(await ScalarAsync(connection, transaction,
                "SELECT CharacterId FROM GuildMember WHERE GuildId=@guild ORDER BY JoinedAtUnixMs, CharacterId LIMIT 1", token,
                ("@guild", guildId)));
            await ExecuteAsync(connection, transaction, "UPDATE Guild SET LeaderCharacterId=@id WHERE GuildId=@guild", token,
                ("@id", successor), ("@guild", guildId));
            await ExecuteAsync(connection, transaction, "UPDATE GuildMember SET MemberRank=2 WHERE CharacterId=@id", token,
                ("@id", successor));
        }

        await transaction.CommitAsync(token);
        return SocialResult.None;
    }

    private async Task<SocialResult> GuildKickAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE LeaderCharacterId=@id", token,
            ("@id", request.CharacterId));
        if (guild is null)
        {
            return SocialResult.NotLeader;
        }

        var target = await FindCharacterAsync(connection, request.Target, token);
        if (target is null || target == request.CharacterId)
        {
            return SocialResult.NotFound;
        }

        // 추방은 멤버 행 하나의 조건부 DELETE라 부분 반영될 두 번째 쓰기가 없다.
        var rows = await ExecuteAsync(connection, null, "DELETE FROM GuildMember WHERE CharacterId=@id AND GuildId=@guild", token,
            ("@id", target.Value), ("@guild", Convert.ToInt64(guild)));
        return rows == 1 ? SocialResult.None : SocialResult.NotFound;
    }
}
