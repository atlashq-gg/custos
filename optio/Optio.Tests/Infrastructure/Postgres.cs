using Npgsql;
using Testcontainers.PostgreSql;

namespace Optio.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL container for the test run. It starts on first use. Each factory gets its own
/// database, and Optio creates it with its migrations. Testcontainers removes the container after
/// the run. Each database keeps its own pool of idle connections after its factory stops, so the
/// container permits more connections than the default of 100.
/// </summary>
internal static class Postgres
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(async () =>
    {
        var container = new PostgreSqlBuilder("postgres:18")
            .WithCommand("-c", "max_connections=500")
            .Build();
        await container.StartAsync();
        return container;
    });

    /// <summary>The connection string of a new, empty database.</summary>
    public static string NewDatabase()
    {
        var container = Container.Value.GetAwaiter().GetResult();
        return new NpgsqlConnectionStringBuilder(container.GetConnectionString())
        {
            Database = $"optio_{Guid.NewGuid():N}",
        }.ConnectionString;
    }
}
