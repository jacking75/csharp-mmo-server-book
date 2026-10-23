using System.Data.Common;

using Microsoft.Extensions.Logging.Abstractions;

using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// 친구와 길드.
///
/// 파티와 달리 Redis가 아니라 Game DB에 둔다. 재시작 뒤에도 남아야 하는 관계이기 때문이다 —
/// "서버 내리면 길드가 사라진다"는 것은 기능이 아니라 사고다.
/// 접속 여부만 Redis가 갖고, 여기서는 다루지 않는다.
///
/// 명령마다 결과로 <see cref="SocialStateData"/> 전체를 돌려준다. 부분 갱신을 만들면
/// 클라이언트가 목록을 스스로 이어 붙여야 하고, 그 접합부가 곧 화면과 서버가 어긋나는 자리가 된다.
/// </summary>
public sealed class SocialRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
    ILogger<SocialRepository>? logger = null, DbWorkerMetrics? metrics = null)
{
    private const string RepositoryName = "social";

    /// <summary>친구 수 상한. 목록 조회가 무한정 커지지 않게 하는 최소한의 방어다.</summary>
    private const int MaxFriends = 50;

    /// <summary>길드원 수 상한.</summary>
    private const int MaxGuildMembers = 30;

    private readonly ILogger _logger = logger ?? NullLogger<SocialRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "FriendCharacterId", "LeaderCharacterId", "CreatedAtUnixMs", "JoinedAtUnixMs", "GuildMember",
        "CharacterId", "MemberRank", "Character", "Nickname", "IsDelete", "GuildId", "Friend", "Guild",
        "Level", "Name"
    ];

    public async Task<CharacterServiceResponse<SocialStateData>> ExecuteAsync(SocialCommandRequestData request, CancellationToken token)
    {
        if (request.CharacterId <= 0 || !Enum.IsDefined((SocialCommand)request.Command))
            return Fail(SocialResult.InvalidRequest);
        // 대상 이름이 빠진 요청은 "없는 대상"으로 다룬다. null 그대로 내려가면 길이 검사에서 예외가 난다.
        request.Target ??= string.Empty;

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            var result = (SocialCommand)request.Command switch
            {
                SocialCommand.FriendAdd => await FriendAddAsync(connection, request, token),
                SocialCommand.FriendRemove => await FriendRemoveAsync(connection, request, token),
                SocialCommand.GuildCreate => await GuildCreateAsync(connection, request, token),
                SocialCommand.GuildJoin => await GuildJoinAsync(connection, request, token),
                SocialCommand.GuildLeave => await GuildLeaveAsync(connection, request, token),
                SocialCommand.GuildKick => await GuildKickAsync(connection, request, token),
                _ => SocialResult.None,
            };

            // 실패해도 현재 상태는 돌려준다. 클라이언트가 "왜 안 됐는지"와 "지금 어떤지"를 함께 봐야 하기 때문이다.
            var state = await ReadStateAsync(connection, request.CharacterId, token);
            return new CharacterServiceResponse<SocialStateData> { Result = (int)result, Data = state };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase(exception, nameof(ExecuteAsync)); }
    }

    private async Task<SocialResult> FriendAddAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var target = await FindCharacterAsync(connection, request.Target, token);
        if (target is null || target == request.CharacterId) return SocialResult.NotFound;
        // 서로 등록하므로 상한도 양쪽 모두에게 지켜야 한다. 요청자만 보면 인기 있는 캐릭터의 목록은 끝없이 는다.
        foreach (var id in new[] { request.CharacterId, target.Value })
            if (Convert.ToInt32(await ScalarAsync(connection, null, "SELECT COUNT(*) FROM Friend WHERE CharacterId=@id", token,
                    ("@id", id))) >= MaxFriends) return SocialResult.Full;

        try
        {
            // 친구는 서로 등록한다. 한쪽만 걸어 두면 "내 목록에는 있는데 상대 목록에는 없는" 상태가 생긴다.
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ExecuteAsync(connection, transaction, "INSERT INTO Friend (CharacterId,FriendCharacterId,CreatedAtUnixMs) VALUES (@a,@b,@now)", token,
                ("@a", request.CharacterId), ("@b", target.Value), ("@now", now));
            await ExecuteAsync(connection, transaction,
                "INSERT INTO Friend (CharacterId,FriendCharacterId,CreatedAtUnixMs) VALUES (@b,@a,@now)", token,
                ("@a", request.CharacterId), ("@b", target.Value), ("@now", now));
            await transaction.CommitAsync(token);
            return SocialResult.None;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            return SocialResult.AlreadyExists;
        }
    }

    private async Task<SocialResult> FriendRemoveAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var target = await FindCharacterAsync(connection, request.Target, token);
        if (target is null) return SocialResult.NotFound;
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var rows = await ExecuteAsync(connection, transaction, "DELETE FROM Friend WHERE CharacterId=@a AND FriendCharacterId=@b", token,
            ("@a", request.CharacterId), ("@b", target.Value));
        await ExecuteAsync(connection, transaction, "DELETE FROM Friend WHERE CharacterId=@b AND FriendCharacterId=@a", token,
            ("@a", request.CharacterId), ("@b", target.Value));
        await transaction.CommitAsync(token);
        return rows == 1 ? SocialResult.None : SocialResult.NotFound;
    }

    private async Task<SocialResult> GuildCreateAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        if (request.Target.Length is < 1 or > 16) return SocialResult.InvalidRequest;
        if (await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId)) is not null)
            return SocialResult.AlreadyExists;

        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ExecuteAsync(connection, transaction, "INSERT INTO Guild (Name,LeaderCharacterId,CreatedAtUnixMs) VALUES (@name,@id,@now)", token,
                ("@name", request.Target), ("@id", request.CharacterId), ("@now", now));
            var guildId = Convert.ToInt64(await ScalarAsync(connection, transaction, "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target)));
            await ExecuteAsync(connection, transaction, "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,2,@now)", token,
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
        if (await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId)) is not null)
            return SocialResult.AlreadyExists;
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target));
        if (guild is null) return SocialResult.NotFound;
        var guildId = Convert.ToInt64(guild);

        // 인원을 세고 넣는 것을 한 트랜잭션으로 묶는다. 따로 하면 동시에 가입한 사람들이 같은 수를 보고 모두 들어와 상한을 넘는다.
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        if (Convert.ToInt32(await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM GuildMember WHERE GuildId=@guild", token, ("@guild", guildId))) >= MaxGuildMembers)
        {
            await transaction.RollbackAsync(token);
            return SocialResult.Full;
        }
        await ExecuteAsync(connection, transaction, "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,0,@now)", token,
            ("@id", request.CharacterId), ("@guild", guildId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        await transaction.CommitAsync(token);
        return SocialResult.None;
    }

    private async Task<SocialResult> GuildLeaveAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId));
        if (guild is null) return SocialResult.NotFound;
        var guildId = Convert.ToInt64(guild);
        var isLeader = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE GuildId=@guild AND LeaderCharacterId=@id", token,
            ("@guild", guildId), ("@id", request.CharacterId)) is not null;

        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        await ExecuteAsync(connection, transaction, "DELETE FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId));
        var remaining = Convert.ToInt32(await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM GuildMember WHERE GuildId=@guild", token, ("@guild", guildId)));
        if (remaining == 0)
        {
            // 마지막 한 명이 나가면 길드도 사라진다. 빈 길드가 이름만 붙잡고 있으면 그 이름을 아무도 못 쓴다.
            await ExecuteAsync(connection, transaction, "DELETE FROM Guild WHERE GuildId=@guild", token, ("@guild", guildId));
        }
        else if (isLeader)
        {
            // 길드장이 나가면 가장 오래된 길드원이 이어받는다. 주인 없는 길드는 아무도 관리할 수 없다.
            var successor = Convert.ToInt64(await ScalarAsync(connection, transaction,
                "SELECT CharacterId FROM GuildMember WHERE GuildId=@guild ORDER BY JoinedAtUnixMs, CharacterId LIMIT 1", token, ("@guild", guildId)));
            await ExecuteAsync(connection, transaction, "UPDATE Guild SET LeaderCharacterId=@id WHERE GuildId=@guild", token,
                ("@id", successor), ("@guild", guildId));
            await ExecuteAsync(connection, transaction, "UPDATE GuildMember SET MemberRank=2 WHERE CharacterId=@id", token, ("@id", successor));
        }

        await transaction.CommitAsync(token);
        return SocialResult.None;
    }

    private async Task<SocialResult> GuildKickAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE LeaderCharacterId=@id", token, ("@id", request.CharacterId));
        if (guild is null) return SocialResult.NotLeader;
        var target = await FindCharacterAsync(connection, request.Target, token);
        if (target is null || target == request.CharacterId) return SocialResult.NotFound;
        // 추방은 멤버 행 하나의 조건부 DELETE라 부분 반영될 두 번째 쓰기가 없다.
        var rows = await ExecuteAsync(connection, null, "DELETE FROM GuildMember WHERE CharacterId=@id AND GuildId=@guild", token,
            ("@id", target.Value), ("@guild", Convert.ToInt64(guild)));
        return rows == 1 ? SocialResult.None : SocialResult.NotFound;
    }

    private async Task<SocialStateData> ReadStateAsync(DbConnection connection, long characterId, CancellationToken token)
    {
        var state = new SocialStateData();
        await ReadAsync(connection, null,
            "SELECT Character.CharacterId,Character.Nickname,Character.Level FROM Friend JOIN Character ON Friend.FriendCharacterId=Character.CharacterId"
            + " WHERE Friend.CharacterId=@id AND Character.IsDelete=0 ORDER BY Character.Nickname", token,
            reader => state.Friends.Add(new FriendEntryData
            {
                CharacterId = Convert.ToInt64(reader.GetValue(0)),
                Name = reader.GetString(1),
                Level = Convert.ToInt32(reader.GetValue(2)),
            }), ("@id", characterId));

        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token, ("@id", characterId));
        if (guild is null) return state;
        var guildId = Convert.ToInt64(guild);

        await ReadAsync(connection, null, "SELECT Name,LeaderCharacterId FROM Guild WHERE GuildId=@guild", token, reader =>
        {
            state.GuildId = guildId;
            state.GuildName = reader.GetString(0);
            state.GuildLeaderCharacterId = Convert.ToInt64(reader.GetValue(1));
        }, ("@guild", guildId));

        await ReadAsync(connection, null,
            "SELECT Character.CharacterId,Character.Nickname,Character.Level,GuildMember.MemberRank FROM GuildMember JOIN Character ON GuildMember.CharacterId=Character.CharacterId"
            + " WHERE GuildMember.GuildId=@guild AND Character.IsDelete=0 ORDER BY GuildMember.MemberRank DESC,Character.Nickname", token,
            reader => state.GuildMembers.Add(new GuildMemberEntryData
            {
                CharacterId = Convert.ToInt64(reader.GetValue(0)),
                Name = reader.GetString(1),
                Level = Convert.ToInt32(reader.GetValue(2)),
                MemberRank = Convert.ToInt32(reader.GetValue(3)),
            }), ("@guild", guildId));
        return state;
    }

    private async Task<long?> FindCharacterAsync(DbConnection connection, string nickname, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(nickname)) return null;
        var value = await ScalarAsync(connection, null, "SELECT CharacterId FROM Character WHERE Nickname=@name AND IsDelete=0", token, ("@name", nickname));
        return value is null ? null : Convert.ToInt64(value);
    }

    // ---- 공통 실행기 ------------------------------------------------------------------------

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

    private CharacterServiceResponse<SocialStateData> FailFromDatabase(Exception exception, string operation)
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:SocialRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[SocialRepository.{Operation}] Database exception. Kind: {Kind} Suppressed: {Suppressed}", operation, kind, suppressed);
        return Fail(SocialResult.Unavailable);
    }

    private static CharacterServiceResponse<SocialStateData> Fail(SocialResult result)
        => new() { Result = (int)result, Data = new SocialStateData() };
}
