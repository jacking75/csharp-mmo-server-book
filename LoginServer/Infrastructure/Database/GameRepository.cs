using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedPersistence;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Database;

public class GameRepository : IGameRepository
{
    private readonly IRelationalConnectionFactory _connections;
    private readonly IMasterDataProvider _master;
    private readonly IDatabaseDialect _database;
    private readonly ILogger<GameRepository> _logger;

    public GameRepository(IRelationalConnectionFactory connections, IMasterDataProvider master, IDatabaseDialect database,
        ILogger<GameRepository> logger)
    {
        _connections = connections;
        _master = master;
        _database = database;
        _logger = logger;
    }

    public async Task<(ErrorCode ErrorCode, IEnumerable<Character> Characters)> GetCharacterList(Int32 worldId,
        Int64 accountId)
    {
        try
        {
            await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
            using var db = _connections.CreateQueryFactory(connection);
            var characters = await db.Query("Character")
                .Where("AccountId", accountId)
                .WhereNot("IsStatus", 1)
                .Where("IsDelete", 0)
                .Select("Level", "Nickname", "CharacterId", "AccountId")
                .GetAsync<Character>();

            return (ErrorCode.None, characters);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetCharacterList] ErrorCode: {ErrorCode}",
                ErrorCode.GetCharacterInfoFail);
            return (ErrorCode.GetCharacterInfoFail, null);
        }
    }

    public async Task<(ErrorCode ErrorCode, List<CharacterLook> Looks)> GetCharacterLookList(Int32 worldId,
        List<Int64> characterIdList)
    {
        if (characterIdList.Count == 0)
        {
            return (ErrorCode.None, []);
        }

        try
        {
            await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
            using var db = _connections.CreateQueryFactory(connection);
            var looks = await db.Query("CharacterLook")
                .WhereIn("CharacterId", characterIdList)
                .Where("IsDelete", false)
                .Select("CharacterId", "Eye", "HairStyle", "Mustache", "Cloak", "Pants", "Dress", "Helmet", "Armor")
                .GetAsync<CharacterLook>();

            return (ErrorCode.None, looks.ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetCharacterLookList] ErrorCode: {ErrorCode}",
                ErrorCode.GetCharacterInfoFail);
            return (ErrorCode.GetCharacterInfoFail, null);
        }
    }

    public async Task<(ErrorCode ErrorCode, Int64 CharacterId)> CreateCharacterWithDefaults(Int64 accountId,
        Int32 worldId, CreateCharacterInfo character)
    {
        await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
        await using var transaction = await _database.BeginWriteTransactionAsync(connection);
        try
        {
            var basic = _master.GetCharacterData((Int32)CreateCharacterData.BasicMode);
            var characterId = await InsertCharacterAsync(connection, transaction, accountId, character, basic);
            await InsertItemsAsync(connection, transaction, characterId, character);
            await InsertLookAsync(connection, transaction, characterId, character);
            await transaction.CommitAsync();
            return (ErrorCode.None, characterId);
        }
        catch (Exception ex)
        {
            var errorCode = ErrorCode.CreateCharacterFailException;
            try
            {
                await transaction.RollbackAsync();
            }
            catch (Exception rollbackException)
            {
                _logger.LogError(rollbackException, "[GameRepository.CreateCharacterWithDefaults] rollback failed");
                errorCode = ErrorCode.CreateCharacterRollbackFail;
            }

            _logger.LogError(ex, "[GameRepository.CreateCharacterWithDefaults] ErrorCode: {ErrorCode}", errorCode);
            return (errorCode, 0);
        }
    }

    public async Task<ErrorCode> ValidCharacterId(Int64 accountId, String nickName, Int32 worldId)
    {
        try
        {
            await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
            await using var command = CreateCommand(connection, null,
                $"SELECT {Quote("AccountId")} FROM {Quote("Character")} WHERE {Quote("Nickname")} = @nickname AND {Quote("IsDelete")} = 0");
            Add(command, "nickname", nickName);
            var value = await command.ExecuteScalarAsync();
            if (value is null || value is DBNull)
            {
                return ErrorCode.CharacterNotExist;
            }

            return Convert.ToInt64(value) == accountId ? ErrorCode.None : ErrorCode.AccountIdMismatch;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.ValidCharacterId] ErrorCode: {ErrorCode}", ErrorCode.DeleteCharacterFail);
            return ErrorCode.DeleteCharacterFail;
        }
    }

    public async Task<ErrorCode> MarkCharacterDeleted(Int64 accountId, String nickName, Int32 worldId,
        ItemStatus itemStatus)
    {
        await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
        await using var transaction = await _database.BeginWriteTransactionAsync(connection);
        try
        {
            var characterId = await GetOwnedActiveCharacterIdAsync(connection, transaction, accountId, nickName);
            if (characterId is null)
            {
                await transaction.RollbackAsync();
                return ErrorCode.CharacterNotExist;
            }

            var characterRows = await ExecuteAsync(connection, transaction,
                $"UPDATE {Quote("Character")} SET {Quote("IsDelete")} = 1 WHERE {Quote("CharacterId")} = @characterId AND {Quote("AccountId")} = @accountId AND {Quote("IsDelete")} = 0",
                ("characterId", characterId.Value), ("accountId", accountId));
            if (characterRows != 1)
            {
                await transaction.RollbackAsync();
                return ErrorCode.CharacterNotExist;
            }

            var lookRows = await ExecuteAsync(connection, transaction,
                $"UPDATE {Quote("CharacterLook")} SET {Quote("IsDelete")} = 1 WHERE {Quote("CharacterId")} = @characterId AND {Quote("IsDelete")} = 0",
                ("characterId", characterId.Value));
            var itemRows = await ExecuteAsync(connection, transaction,
                $"UPDATE {Quote("CharacterItem")} SET {Quote("Status")} = @status WHERE {Quote("CharacterId")} = @characterId",
                ("status", (Int32)itemStatus), ("characterId", characterId.Value));
            if (lookRows != 1 || itemRows == 0)
            {
                throw new InvalidOperationException("Character child rows are missing.");
            }

            await transaction.CommitAsync();
            return ErrorCode.None;
        }
        catch (Exception ex)
        {
            try
            {
                await transaction.RollbackAsync();
            }
            catch (Exception rollbackException)
            {
                _logger.LogError(rollbackException, "[GameRepository.MarkCharacterDeleted] rollback failed");
            }

            _logger.LogError(ex, "[GameRepository.MarkCharacterDeleted] ErrorCode: {ErrorCode}",
                ErrorCode.DeleteCharacterFail);
            return ErrorCode.DeleteCharacterFail;
        }
    }

    public async Task<(ErrorCode ErrorCode, EnterFieldCharacterInfo Info)> GetEnterFieldInfo(String nickName,
        Int32 worldId)
    {
        try
        {
            await using var connection = await _connections.OpenAsync(GameConnectionName(worldId));
            using var db = _connections.CreateQueryFactory(connection);
            var info = await db.Query("Character")
                .Where("Nickname", nickName)
                .Where("IsDelete", 0)
                .Select("AccountId", "CharacterId", "ChannelNum")
                .FirstOrDefaultAsync<EnterFieldCharacterInfo>();

            return info is null ? (ErrorCode.CharacterNotExist, null) : (ErrorCode.None, info);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetEnterFieldInfo] ErrorCode: {ErrorCode}",
                ErrorCode.CharacterNotExist);
            return (ErrorCode.CharacterNotExist, null);
        }
    }

    private async Task<Int64> InsertCharacterAsync(DbConnection connection, DbTransaction transaction, Int64 accountId,
        CreateCharacterInfo character, MasterCharacterInfo basic)
    {
        var sql = $"INSERT INTO {Quote("Character")} ({Quote("AccountId")}, {Quote("Nickname")}, {Quote("Exp")}, {Quote("Level")}, {Quote("Hp")}, {Quote("Mp")}, {Quote("LocationX")}, {Quote("LocationY")}, {Quote("Gold")}) VALUES (@accountId, @nickname, @exp, @level, @hp, @mp, @locationX, @locationY, @gold)";
        if (_database.Provider == DatabaseProvider.PostgreSql)
        {
            sql += $" RETURNING {Quote("CharacterId")}";
        }

        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "accountId", accountId);
        Add(command, "nickname", character.Nickname);
        Add(command, "exp", basic.Exp);
        Add(command, "level", basic.Level);
        Add(command, "hp", basic.Hp);
        Add(command, "mp", basic.Mp);
        Add(command, "locationX", basic.LocationX);
        Add(command, "locationY", basic.LocationY);
        Add(command, "gold", basic.Gold);

        if (_database.Provider == DatabaseProvider.PostgreSql)
        {
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        await command.ExecuteNonQueryAsync();
        await using var idCommand = CreateCommand(connection, transaction, _database.Provider == DatabaseProvider.Sqlite
            ? "SELECT last_insert_rowid()"
            : "SELECT LAST_INSERT_ID()");
        return Convert.ToInt64(await idCommand.ExecuteScalarAsync());
    }

    private async Task InsertItemsAsync(DbConnection connection, DbTransaction transaction, Int64 characterId,
        CreateCharacterInfo character)
    {
        var codes = new[]
        {
            character.Dress, character.Pants, character.HairStyle, character.Mustache,
            character.Cloak, character.Helmet, character.Armor
        };
        var sql = $"INSERT INTO {Quote("CharacterItem")} ({Quote("CharacterId")}, {Quote("Code")}) VALUES (@characterId, @code)";
        foreach (var code in codes)
        {
            var rows = await ExecuteAsync(connection, transaction, sql, ("characterId", characterId), ("code", code));
            if (rows != 1)
            {
                throw new InvalidOperationException("Character item insertion failed.");
            }
        }
    }

    private async Task InsertLookAsync(DbConnection connection, DbTransaction transaction, Int64 characterId,
        CreateCharacterInfo character)
    {
        var sql = $"INSERT INTO {Quote("CharacterLook")} ({Quote("CharacterId")}, {Quote("Dress")}, {Quote("Pants")}, {Quote("Eye")}, {Quote("HairStyle")}, {Quote("Mustache")}, {Quote("Cloak")}, {Quote("Helmet")}, {Quote("Armor")}) VALUES (@characterId, @dress, @pants, @eye, @hairStyle, @mustache, @cloak, @helmet, @armor)";
        var rows = await ExecuteAsync(connection, transaction, sql,
            ("characterId", characterId), ("dress", character.Dress), ("pants", character.Pants),
            ("eye", character.Eye), ("hairStyle", character.HairStyle), ("mustache", character.Mustache),
            ("cloak", character.Cloak), ("helmet", character.Helmet), ("armor", character.Armor));
        if (rows != 1)
        {
            throw new InvalidOperationException("Character look insertion failed.");
        }
    }

    private async Task<Int64?> GetOwnedActiveCharacterIdAsync(DbConnection connection, DbTransaction transaction,
        Int64 accountId, String nickName)
    {
        var lockSuffix = _database.Provider == DatabaseProvider.Sqlite ? String.Empty : " FOR UPDATE";
        var sql = $"SELECT {Quote("CharacterId")} FROM {Quote("Character")} WHERE {Quote("Nickname")} = @nickname AND {Quote("AccountId")} = @accountId AND {Quote("IsDelete")} = 0{lockSuffix}";
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "nickname", nickName);
        Add(command, "accountId", accountId);
        var value = await command.ExecuteScalarAsync();
        return value is null || value is DBNull ? null : Convert.ToInt64(value);
    }

    private async Task<Int32> ExecuteAsync(DbConnection connection, DbTransaction transaction, String sql,
        params (String Name, Object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters)
        {
            Add(command, name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction transaction, String sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, String name, Object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = $"@{name}";
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private String Quote(String identifier)
    {
        return _database.Provider == DatabaseProvider.MySql ? $"`{identifier}`" : $"\"{identifier}\"";
    }

    private static String GameConnectionName(Int32 worldId)
    {
        return $"GameWorld{worldId}";
    }
}
