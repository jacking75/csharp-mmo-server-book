using Microsoft.Extensions.Options;
using SharedPersistence;

/// <summary>연결 팩터리가 Provider 설정을 지키고, SQLite 파일 하나에 기본 CRUD 가 도는지 본다.</summary>
internal static class SqliteProbeChecks
{
    public static void VerifyUnknownProviderRejected()
    {
        var invalidProviderRejected = false;
        try
        {
            _ = new RelationalConnectionFactory(Options.Create(new RelationalDatabaseOptions { Provider = "Unknown" }));
        }
        catch (InvalidOperationException)
        {
            invalidProviderRejected = true;
        }

        if (!invalidProviderRejected)
        {
            throw new InvalidOperationException("미등록 Provider가 거절되지 않았다.");
        }
    }

    public static async Task VerifyBasicCrudAsync(string databasePath)
    {
        await File.WriteAllBytesAsync(databasePath, []);
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = Path.GetDirectoryName(databasePath),
            Connections = new Dictionary<string, string>
            {
                ["Probe"] = $"Data Source={Path.GetFileName(databasePath)};Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            }
        };
        var factory = new RelationalConnectionFactory(Options.Create(options));

        await using var connection = await factory.OpenAsync("Probe");
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Probe (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "INSERT INTO Probe (Value) VALUES ('ok');";
        await command.ExecuteNonQueryAsync();

        command.CommandText = "SELECT COUNT(*) FROM Probe;";
        var count = Convert.ToInt32(await command.ExecuteScalarAsync());
        if (count != 1)
        {
            throw new InvalidOperationException("Sqlite 기본 CRUD 검증에 실패했다.");
        }
    }
}
