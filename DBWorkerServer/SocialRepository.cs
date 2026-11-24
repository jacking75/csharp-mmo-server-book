using System.Data.Common;

using Microsoft.Extensions.Logging.Abstractions;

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
public sealed partial class SocialRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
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
        {
            return Fail(SocialResult.InvalidRequest);
        }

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase(exception, nameof(ExecuteAsync));
        }
    }

    private async Task<SocialResult> FriendAddAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        var target = await FindCharacterAsync(connection, request.Target, token);
        if (target is null || target == request.CharacterId)
        {
            return SocialResult.NotFound;
        }

        // 서로 등록하므로 상한도 양쪽 모두에게 지켜야 한다. 요청자만 보면 인기 있는 캐릭터의 목록은 끝없이 는다.
        foreach (var id in new[] { request.CharacterId, target.Value })
        {
            var friendCount = Convert.ToInt32(await ScalarAsync(connection, null, "SELECT COUNT(*) FROM Friend WHERE CharacterId=@id",
                token, ("@id", id)));
            if (friendCount >= MaxFriends)
            {
                return SocialResult.Full;
            }
        }

        try
        {
            // 친구는 서로 등록한다. 한쪽만 걸어 두면 "내 목록에는 있는데 상대 목록에는 없는" 상태가 생긴다.
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ExecuteAsync(connection, transaction,
                "INSERT INTO Friend (CharacterId,FriendCharacterId,CreatedAtUnixMs) VALUES (@a,@b,@now)", token,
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
        if (target is null)
        {
            return SocialResult.NotFound;
        }

        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var rows = await ExecuteAsync(connection, transaction, "DELETE FROM Friend WHERE CharacterId=@a AND FriendCharacterId=@b", token,
            ("@a", request.CharacterId), ("@b", target.Value));
        await ExecuteAsync(connection, transaction, "DELETE FROM Friend WHERE CharacterId=@b AND FriendCharacterId=@a", token,
            ("@a", request.CharacterId), ("@b", target.Value));
        await transaction.CommitAsync(token);
        return rows == 1 ? SocialResult.None : SocialResult.NotFound;
    }

    private async Task<SocialStateData> ReadStateAsync(DbConnection connection, long characterId, CancellationToken token)
    {
        var state = new SocialStateData();
        await ReadAsync(connection, null,
            "SELECT Character.CharacterId,Character.Nickname,Character.Level"
            + " FROM Friend JOIN Character ON Friend.FriendCharacterId=Character.CharacterId"
            + " WHERE Friend.CharacterId=@id AND Character.IsDelete=0 ORDER BY Character.Nickname", token,
            reader => state.Friends.Add(new FriendEntryData
            {
                CharacterId = Convert.ToInt64(reader.GetValue(0)),
                Name = reader.GetString(1),
                Level = Convert.ToInt32(reader.GetValue(2)),
            }), ("@id", characterId));

        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token,
            ("@id", characterId));
        if (guild is null)
        {
            return state;
        }

        var guildId = Convert.ToInt64(guild);

        await ReadAsync(connection, null, "SELECT Name,LeaderCharacterId FROM Guild WHERE GuildId=@guild", token, reader =>
        {
            state.GuildId = guildId;
            state.GuildName = reader.GetString(0);
            state.GuildLeaderCharacterId = Convert.ToInt64(reader.GetValue(1));
        }, ("@guild", guildId));

        await ReadAsync(connection, null,
            "SELECT Character.CharacterId,Character.Nickname,Character.Level,GuildMember.MemberRank"
            + " FROM GuildMember JOIN Character ON GuildMember.CharacterId=Character.CharacterId"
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
        if (string.IsNullOrWhiteSpace(nickname))
        {
            return null;
        }

        var value = await ScalarAsync(connection, null, "SELECT CharacterId FROM Character WHERE Nickname=@name AND IsDelete=0", token,
            ("@name", nickname));
        return value is null ? null : Convert.ToInt64(value);
    }
}
