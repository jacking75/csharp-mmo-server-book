using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace DBWorkerServer;

public sealed class CharacterRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options)
{
    private static readonly string[] SqlIdentifiers =
    [
        "CharacterRuntime", "OperationReceipt", "CharacterBasicLook", "CharacterItem", "CharacterLook",
        "CharacterInfo", "Character", "LeaseExpiresAtUnixMs", "CompletedAtUnixMs", "HashedPassword",
        "CharacterItemId", "CharacterId", "ExpectedVersion", "StateVersion", "OwnerEpoch", "OwnerId",
        "PayloadHash", "ResponseJson", "RequestId", "Operation", "AccountId", "Nickname", "ChannelNum",
        "IsStatus", "IsDelete", "PositionX", "PositionY", "MapId", "HairStyle", "Mustache", "Dress",
        "Pants", "Cloak", "Helmet", "Armor", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY",
        "Gold", "Code", "Type", "Status", "Eye"
    ];

    public async Task<CharacterServiceResponse<CharacterListData>> ListAsync(long accountId, CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            using var db = connections.CreateQueryFactory(connection);
            var characters = (await db.Query("Character").Where("AccountId", accountId).Where("IsDelete", 0)
                .Where("IsStatus", 0).Select("CharacterId", "AccountId", "Level", "Nickname").GetAsync<CharacterSummary>()).ToList();
            var looks = characters.Count == 0 ? [] : (await db.Query("CharacterLook").WhereIn("CharacterId", characters.Select(x => x.CharacterId))
                .Where("IsDelete", 0).Select("CharacterId", "Eye", "HairStyle", "Mustache", "Cloak", "Pants", "Dress", "Armor", "Helmet").GetAsync<CharacterAppearance>()).ToList();
            return Ok(new CharacterListData { Characters = characters, Looks = looks });
        }
        catch { return Fail<CharacterListData>(CharacterServiceResult.DatabaseFailure, 13); }
    }

    public async Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Master", token);
            using var db = connections.CreateQueryFactory(connection);
            var codes = (await db.Query("CharacterBasicLook").Select("Code", "Type").GetAsync<BasicLook>()).ToDictionary(x => x.Type, x => x.Code);
            if (!Enumerable.Range(1, 7).All(codes.ContainsKey)) return Fail<CharacterDefaultsData>(CharacterServiceResult.NotFound, 26);
            return Ok(new CharacterDefaultsData { Eye = 0, Armor = codes[1], Helmet = codes[2], HairStyle = codes[3], Cloak = codes[4], Dress = codes[5], Pants = codes[6], Mustache = codes[7] });
        }
        catch { return Fail<CharacterDefaultsData>(CharacterServiceResult.DatabaseFailure, 26); }
    }

    public Task<CharacterServiceResponse<long>> CreateAsync(CharacterCreateRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => CreateAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<long>> CreateAttemptAsync(CharacterCreateRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.Character.Nickname) || request.Character.Nickname.Trim().Length > 8)
            return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var defaults = await DefaultsAsync(token);
            if (defaults.Result != 0 || !SameLook(defaults.Data!, request.Character)) return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<long>(connection, transaction, request.RequestId, "create", payloadHash, token);
            if (existing is not null) return existing;
            await ReserveReceiptAsync(connection, transaction, request.RequestId, "create", payloadHash, token);
            var basic = await BasicAsync(token);
            var id = await InsertCharacterAsync(connection, transaction, request.AccountId, request.Character.Nickname.Trim(), basic, token);
            var fields = request.Character;
            foreach (var code in new[] { fields.Dress, fields.Pants, fields.HairStyle, fields.Mustache, fields.Cloak, fields.Helmet, fields.Armor })
                await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId, Code) VALUES (@id, @code)", token, ("@id", id), ("@code", code));
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterLook (CharacterId, Dress, Pants, Eye, HairStyle, Mustache, Cloak, Helmet, Armor) VALUES (@id,@dress,@pants,@eye,@hair,@mustache,@cloak,@helmet,@armor)", token,
                ("@id", id), ("@dress", fields.Dress), ("@pants", fields.Pants), ("@eye", fields.Eye), ("@hair", fields.HairStyle), ("@mustache", fields.Mustache), ("@cloak", fields.Cloak), ("@helmet", fields.Helmet), ("@armor", fields.Armor));
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterRuntime (CharacterId, MapId, PositionX, PositionY) VALUES (@id,1,1312,896)", token, ("@id", id));
            var response = Ok(id, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch { return Fail<long>(CharacterServiceResult.DatabaseFailure, 14, request.RequestId); }
    }

    public Task<CharacterServiceResponse<object>> DeleteAsync(CharacterDeleteRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => DeleteAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> DeleteAttemptAsync(CharacterDeleteRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || request.CharacterId <= 0 || string.IsNullOrWhiteSpace(request.NickName)) return Fail<object>(CharacterServiceResult.InvalidRequest, 16);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var hash = Hash(request); var prior = await ReceiptAsync<object>(connection, transaction, request.RequestId, "delete", hash, token);
            if (prior is not null) return prior;
            await ReserveReceiptAsync(connection, transaction, request.RequestId, "delete", hash, token);
            var rows = await ExecuteAsync(connection, transaction, "UPDATE Character SET IsDelete=1 WHERE CharacterId=@id AND AccountId=@account AND Nickname=@name AND IsDelete=0 AND NOT EXISTS (SELECT 1 FROM CharacterRuntime WHERE CharacterId=@id AND OwnerId IS NOT NULL)", token, ("@id", request.CharacterId), ("@account", request.AccountId), ("@name", request.NickName));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.OwnershipMismatch, 16, request.RequestId); }
            await ExecuteAsync(connection, transaction, "UPDATE CharacterLook SET IsDelete=1 WHERE CharacterId=@id", token, ("@id", request.CharacterId));
            await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET Status=1 WHERE CharacterId=@id", token, ("@id", request.CharacterId));
            var response = Ok<object>(new(), request.RequestId); await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token); await transaction.CommitAsync(token); return response;
        }
        catch { return Fail<object>(CharacterServiceResult.DatabaseFailure, 16, request.RequestId); }
    }

    public async Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(CharacterEntryRequest request, CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Game", token); using var db = connections.CreateQueryFactory(connection);
            var entry = await db.Query("Character").Join("CharacterRuntime", "Character.CharacterId", "CharacterRuntime.CharacterId")
                .Where("Character.AccountId", request.AccountId).Where("Character.Nickname", request.NickName).Where("Character.IsDelete", 0)
                .Select("Character.AccountId", "Character.CharacterId", "Character.ChannelNum", "CharacterRuntime.MapId").FirstOrDefaultAsync<CharacterEntryData>();
            return entry is null ? Fail<CharacterEntryData>(CharacterServiceResult.NotFound, 11) : Ok(entry);
        }
        catch { return Fail<CharacterEntryData>(CharacterServiceResult.DatabaseFailure, 13); }
    }

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(RuntimeAcquireRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcquireAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> AcquireAttemptAsync(RuntimeAcquireRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId)) return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token); await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)", token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.Busy); }
            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token); await transaction.CommitAsync(token); return Ok(data, request.RequestId);
        }
        catch { return Fail<RuntimeData>(CharacterServiceResult.DatabaseFailure); }
    }

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(RuntimeSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => SaveAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> SaveAttemptAsync(RuntimeSaveRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId) || request.MapId <= 0 || !float.IsFinite(request.PositionX) || !float.IsFinite(request.PositionY)) return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token); await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<RuntimeData>(connection, transaction, request.RequestId, "runtime-save", payloadHash, token);
            if (existing is not null) return existing;
            await ReserveReceiptAsync(connection, transaction, request.RequestId, "runtime-save", payloadHash, token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.VersionConflict); }
            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token);
            var response = Ok(data, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch { return Fail<RuntimeData>(CharacterServiceResult.DatabaseFailure); }
    }

    public async Task<CharacterServiceResponse<object>> ReleaseAsync(RuntimeLeaseRequest request, CancellationToken token)
    {
        try { using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token); await using var c = await connections.OpenAsync("Game", token); await ExecuteAsync(c, null, "UPDATE CharacterRuntime SET OwnerId=NULL, LeaseExpiresAtUnixMs=NULL WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch", token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch)); return Ok<object>(new()); }
        catch { return Fail<object>(CharacterServiceResult.DatabaseFailure); }
    }

    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var cmd = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id"); Add(cmd, "@id", id); await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(CharacterServiceResult.RequestConflict, 29, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }
    private async Task ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    { await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,'',0)", token, ("@id", id), ("@operation", operation), ("@hash", hash)); }
    private async Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
    { await ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token, ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())); }
    private async Task<RuntimeData> RuntimeAsync(DbConnection c, DbTransaction t, long id, CancellationToken token) { await using var cmd = Command(c, t, "SELECT MapId,PositionX,PositionY,StateVersion,OwnerEpoch FROM CharacterRuntime WHERE CharacterId=@id"); Add(cmd,"@id",id); await using var r=await cmd.ExecuteReaderAsync(token); if(!await r.ReadAsync(token)) throw new InvalidOperationException(); return new RuntimeData { MapId=r.GetInt32(0), PositionX=Convert.ToSingle(r.GetValue(1)), PositionY=Convert.ToSingle(r.GetValue(2)), StateVersion=r.GetInt64(3), OwnerEpoch=r.GetInt64(4)}; }
    private async Task<Basic> BasicAsync(CancellationToken token) { await using var c=await connections.OpenAsync("Master",token); await using var cmd=Command(c,null,"SELECT Exp,Level,Hp,Mp,LocationX,LocationY,Gold FROM CharacterInfo WHERE Code=0"); await using var r=await cmd.ExecuteReaderAsync(token); if(!await r.ReadAsync(token)) throw new InvalidOperationException(); return new Basic(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),r.GetInt32(4),r.GetInt32(5),r.GetInt64(6)); }
    private async Task<long> InsertCharacterAsync(DbConnection c, DbTransaction t, long account, string name, Basic b, CancellationToken token) { var sql="INSERT INTO Character (AccountId,Nickname,Exp,Level,Hp,Mp,LocationX,LocationY,Gold) VALUES (@account,@name,@exp,@level,@hp,@mp,@x,@y,@gold)"+(dialect.Provider==DatabaseProvider.PostgreSql?" RETURNING CharacterId":""); await using var cmd=Command(c,t,sql); Add(cmd,"@account",account);Add(cmd,"@name",name);Add(cmd,"@exp",b.Exp);Add(cmd,"@level",b.Level);Add(cmd,"@hp",b.Hp);Add(cmd,"@mp",b.Mp);Add(cmd,"@x",b.X);Add(cmd,"@y",b.Y);Add(cmd,"@gold",b.Gold); if(dialect.Provider==DatabaseProvider.PostgreSql)return Convert.ToInt64(await cmd.ExecuteScalarAsync(token)); await cmd.ExecuteNonQueryAsync(token); await using var id=Command(c,t,dialect.Provider==DatabaseProvider.Sqlite?"SELECT last_insert_rowid()":"SELECT LAST_INSERT_ID()");return Convert.ToInt64(await id.ExecuteScalarAsync(token)); }
    private DbCommand Command(DbConnection c, DbTransaction? t, string sql) { var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText=SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);return cmd; }
    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql,CancellationToken token,params (string,object)[] ps) { await using var cmd=Command(c,t,sql);foreach(var p in ps)Add(cmd,p.Item1,p.Item2);return await cmd.ExecuteNonQueryAsync(token); }
    private static void Add(DbCommand c,string name,object value){var p=c.CreateParameter();p.ParameterName=name;p.Value=value;c.Parameters.Add(p);}
    private static async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(attempt * 20), token);
        }

        return last!;
    }
    private static CharacterServiceResponse<T> Ok<T>(T data,string requestId="")=>new(){Result=0,Data=data,RequestId=requestId}; private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult result,int error=0,string id="")=>new(){Result=(int)result,CharacterErrorCode=error,RequestId=id}; private static bool ValidRequestId(string id)=>Guid.TryParseExact(id,"N",out _); private static bool ValidOwner(string id)=>!string.IsNullOrWhiteSpace(id)&&id.Length<=96; private static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant(); private static bool SameLook(CharacterDefaultsData d,CharacterCreateData c)=>d.Eye==c.Eye&&d.Armor==c.Armor&&d.Helmet==c.Helmet&&d.HairStyle==c.HairStyle&&d.Cloak==c.Cloak&&d.Dress==c.Dress&&d.Pants==c.Pants&&d.Mustache==c.Mustache;
    private sealed class BasicLook { public int Code {get;set;} public int Type {get;set;} } private sealed record Basic(int Exp,int Level,int Hp,int Mp,int X,int Y,long Gold);
}
