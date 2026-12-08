using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Storage;

/// <summary>
/// The metrics of the factory orders that need a clock (issue #289). Each minute, it counts the
/// crates of the orders of the current war whose estimated end is after the last run and not
/// after now, and replaces the snapshot of the active orders for the gauge. The first run is
/// after one minute. A restart counts no orders of the time before it.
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

    /// <summary>Counts the orders that ended in (<paramref name="after"/>, <paramref
    /// name="now"/>], and sets the active orders at <paramref name="now"/>.</summary>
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
            metrics.SetActiveOrders([]);
            return;
        }

        var orders = services
            .GetRequiredService<CustosDbContext>()
            .FactoryOrders.AsNoTracking()
            .Where(o => o.WarId == war.WarId);
        var finished = await orders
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

        var active = await orders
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
            .Select(g => new ActiveOrders(g.Key.GuildId, g.Key.Category, g.Count()))
            .ToListAsync(cancellationToken);
        metrics.SetActiveOrders(active);
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The server could not record the metrics of the factory orders."
    )]
    private static partial void LogRecordFailed(ILogger logger, Exception exception);
}
