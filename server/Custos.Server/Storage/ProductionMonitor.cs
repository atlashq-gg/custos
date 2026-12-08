using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Storage;

/// <summary>
/// The metrics of the factory batches that need a clock (issue #289). Each minute, it counts the
/// crates of the batches of the current war whose estimated end is after the last run and not
/// after now, and replaces the snapshot of the active batches for the gauge. The first run is
/// after one minute. A restart counts no batches of the time before it.
/// </summary>
internal sealed partial class ProductionMonitor(
    IServiceScopeFactory scopes,
    ServerMetrics metrics,
    TimeProvider time,
    ILogger<ProductionMonitor> logger
) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var last = time.GetUtcNow();
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = time.GetUtcNow();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RecordAsync(scope.ServiceProvider, last, now, stoppingToken);
                // After a failure, the next run counts the time of this run too.
                last = now;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogRecordFailed(logger, e);
            }
        }
    }

    /// <summary>Counts the batches that ended in (<paramref name="after"/>, <paramref
    /// name="now"/>], and sets the active batches at <paramref name="now"/>.</summary>
    internal async Task RecordAsync(
        IServiceProvider services,
        DateTimeOffset after,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var war = await services.GetRequiredService<WarRegistry>().CurrentAsync(cancellationToken);
        if (war is null)
        {
            metrics.SetActiveBatches([]);
            return;
        }

        var batches = services
            .GetRequiredService<CustosDbContext>()
            .FactoryBatches.AsNoTracking()
            .Where(o => o.WarId == war.WarId);
        var finished = await batches
            .Where(o => o.FinishedAt > after && o.FinishedAt <= now)
            .GroupBy(o => new
            {
                o.GuildId,
                o.Category,
                o.CodeName,
            })
            .Select(g => new
            {
                g.Key.GuildId,
                g.Key.Category,
                g.Key.CodeName,
                Crates = g.Sum(o => (long)o.Crates),
            })
            .ToListAsync(cancellationToken);
        foreach (var f in finished)
        {
            metrics.ProductionCrate(
                f.GuildId,
                war.WarNumber,
                f.Category,
                f.CodeName,
                ProductionStage.Finished,
                f.Crates
            );
        }

        var active = await batches
            .Where(o => o.StartedAt <= now && o.FinishedAt > now)
            .Select(o => new
            {
                o.GuildId,
                o.Category,
                o.StructureId,
                o.UserId,
                o.StartedAt,
            })
            .Distinct()
            .GroupBy(o => new { o.GuildId, o.Category })
            .Select(g => new ActiveBatches(g.Key.GuildId, g.Key.Category, g.Count()))
            .ToListAsync(cancellationToken);
        metrics.SetActiveBatches(active);
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The server could not record the metrics of the factory batches."
    )]
    private static partial void LogRecordFailed(ILogger logger, Exception exception);
}
