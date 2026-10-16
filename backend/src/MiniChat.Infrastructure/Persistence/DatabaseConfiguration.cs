using Microsoft.Extensions.Configuration;
using Npgsql;

namespace MiniChat.Infrastructure.Persistence;

public static class DatabaseConfiguration
{
    public static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("MiniChat");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            // Never allow PostgreSQL error detail to expose message content on constraint failures.
            return new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = false, LogParameters = false }.ConnectionString;
        }

        string Required(string key) => configuration[key] is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Missing database configuration: {key}.");

        return new NpgsqlConnectionStringBuilder
        {
            Host = Required("POSTGRES_HOST"),
            Port = int.Parse(Required("POSTGRES_PORT"), System.Globalization.CultureInfo.InvariantCulture),
            Database = Required("POSTGRES_DB"),
            Username = Required("POSTGRES_USER"),
            Password = Required("POSTGRES_PASSWORD"),
            IncludeErrorDetail = false,
            LogParameters = false
        }.ConnectionString;
    }
}
