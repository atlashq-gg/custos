using Optio.Endpoints;
using Optio.Queries;

namespace Optio.Storage;

internal static class StorageSetup
{
    public static bool IsEnabled(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(
            configuration.GetConnectionString(OptioDbContext.ConnectionName)
        );

    /// <summary>
    /// Registers the database when the configuration has its connection string. Without it,
    /// Optio keeps no guild settings and no usage rows, and has no commands.
    /// </summary>
    public static IHostApplicationBuilder AddOptioStorage(this IHostApplicationBuilder builder)
    {
        if (!IsEnabled(builder.Configuration))
            return builder;

        // No retries: Discord and Custos answer a failure, and the user tries again. The check of
        // readiness is below, with the tag of the readiness endpoint.
        builder.AddNpgsqlDbContext<OptioDbContext>(
            OptioDbContext.ConnectionName,
            settings =>
            {
                settings.DisableRetry = true;
                settings.DisableHealthChecks = true;
            },
            OptioDbContext.Configure
        );
        builder.Services.AddScoped<GuildSettingsStore>();
        builder.Services.AddScoped<OperatorLimitStore>();
        builder.Services.AddScoped<ScheduleStore>();
        builder.Services.AddScoped<MemberTimeoutStore>();
        builder.Services.AddScoped<MemoryStore>();
        builder
            .Services.AddHttpClient(WarApiCurrentWar.HttpClientName)
            .AddStandardResilienceHandler(WarApiCurrentWar.Resilience);
        builder.Services.AddSingleton<ICurrentWar, WarApiCurrentWar>();
        builder.Services.AddSingleton<IMemberTimeouts, MemberTimeouts>();
        builder.Services.AddSingleton<UsageWindow>();
        builder.Services.AddScoped<UsageReport>();
        builder
            .Services.AddHealthChecks()
            .AddDbContextCheck<OptioDbContext>("database", tags: [Health.ReadyTag]);

        // The migrator must start first: hosted services start in the order of registration.
        builder.Services.AddHostedService<DatabaseMigrator>();
        builder.Services.AddSingleton<StoragePurge>();
        builder.Services.AddHostedService(services => services.GetRequiredService<StoragePurge>());
        return builder;
    }
}
