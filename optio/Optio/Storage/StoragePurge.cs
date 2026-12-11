using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Optio.Storage;

/// <summary>Removes the usage rows older than <see cref="OptioOptions.UsageRetentionDays"/>, and
/// the memories after their end or of an earlier war, when Optio starts and then each day.
/// With no known war, the memories of a war stay.</summary>
internal sealed partial class StoragePurge(
    IServiceScopeFactory scopes,
    ICurrentWar war,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<StoragePurge> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), time);
        do
        {
            try
            {
                await PurgeAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                LogPurgeFailed(logger, e);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Removes the old rows, and gives their numbers.</summary>
    public async Task<(int Usage, int Memories)> PurgeAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var before = now.AddDays(-options.Value.UsageRetentionDays);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptioDbContext>();
        var usage = await db
            .QueryUsage.Where(u => u.At < before)
            .ExecuteDeleteAsync(cancellationToken);
        var current = await war.GetAsync(cancellationToken);
        var memories = await db
            .Memories.Where(m =>
                m.ExpiresAt <= now || current != null && m.WarId != null && m.WarId != current
            )
            .ExecuteDeleteAsync(cancellationToken);
        return (usage, memories);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The removal of old rows failed")]
    private static partial void LogPurgeFailed(ILogger logger, Exception e);
}
