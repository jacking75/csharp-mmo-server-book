using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SharedPersistence;

public static class DatabaseRegistration
{
    public static IServiceCollection AddRelationalPersistence(this IServiceCollection services,
        IConfiguration configuration, Action<RelationalDatabaseOptions>? configureDefaults = null)
    {
        var section = configuration.GetSection(RelationalDatabaseOptions.SectionName);
        if (!section.Exists() && configureDefaults is null)
        {
            throw new InvalidOperationException("RelationalDatabase 설정이 필요하다.");
        }

        services.AddOptions<RelationalDatabaseOptions>()
            .Bind(section)
            .Validate(options => IsValid(options, out _), "RelationalDatabase 설정이 유효하지 않다.")
            .ValidateOnStart();

        if (configureDefaults is not null)
        {
            services.PostConfigure(configureDefaults);
        }

        services.AddSingleton<IRelationalConnectionFactory, RelationalConnectionFactory>();
        services.AddSingleton<IDatabaseDialect>(CreateDialect);
        services.AddSingleton<SchemaProbe>();
        return services;
    }

    private static bool IsValid(RelationalDatabaseOptions options, out string error)
    {
        try
        {
            _ = options.GetProvider();
            if (options.Connections.Count == 0)
            {
                error = "Connections 설정이 비어 있다.";
                return false;
            }

            if (options.GetProvider() == DatabaseProvider.Sqlite && string.IsNullOrWhiteSpace(options.DataDirectory))
            {
                error = "Sqlite Provider에는 DataDirectory 설정이 필요하다.";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static IDatabaseDialect CreateDialect(IServiceProvider services)
    {
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<RelationalDatabaseOptions>>().Value;
        return options.GetProvider() switch
        {
            DatabaseProvider.Sqlite => new SqliteDatabaseDialect(),
            DatabaseProvider.MySql => new MySqlDatabaseDialect(),
            DatabaseProvider.PostgreSql => new PostgreSqlDatabaseDialect(),
            _ => throw new InvalidOperationException("지원하지 않는 관계형 DB Provider다.")
        };
    }
}
