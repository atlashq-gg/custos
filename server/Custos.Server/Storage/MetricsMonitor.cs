using Custos.Server.Pins.Stockpiles;
using Custos.Server.Pins.Tech;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Storage;

/// <summary>
/// The metrics that need a clock. Each minute, it replaces the snapshots of the gauges from the
/// database: the crates of the factory batches of the current war up to now and the active
/// batches (issue #289), and the current state of the pin workflows (issue #298). The first run is
/// after one minute.
/// </summary>
internal sealed partial class MetricsMonitor(
    IServiceScopeFactory scopes,
    ServerMetrics metrics,
    TimeProvider time,
    ILogger<MetricsMonitor> logger
) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>The tag value of the public stockpile, which has no name.</summary>
    public const string PublicStockpile = "public";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RecordAsync(scope.ServiceProvider, time.GetUtcNow(), stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogRecordFailed(logger, e);
            }
        }
    }

    /// <summary>Sets the production and the state of the pin workflows at <paramref
    /// name="now"/>.</summary>
    internal async Task RecordAsync(
        IServiceProvider services,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var war = await services.GetRequiredService<WarRegistry>().CurrentAsync(cancellationToken);
        if (war is null)
        {
            metrics.SetProduction([], []);
            metrics.SetPinState(PinState.Empty);
            return;
        }

        var db = services.GetRequiredService<CustosDbContext>();
        await RecordProductionAsync(db, war, now, cancellationToken);
        metrics.SetPinState(await ReadPinStateAsync(db, war.WarId, cancellationToken));
    }

    private async Task RecordProductionAsync(
        CustosDbContext db,
        War war,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var batches = db.FactoryBatches.AsNoTracking().Where(o => o.WarId == war.WarId);
        var totals = await batches
            .Where(o => o.StartedAt <= now)
            .GroupBy(o => new
            {
                o.GuildId,
                o.Category,
                o.CodeName,
            })
            .Select(g => new ProductionCrates(
                g.Key.GuildId,
                war.WarNumber,
                g.Key.Category,
                g.Key.CodeName,
                g.Sum(o => (long)o.Crates),
                g.Sum(o => o.FinishedAt <= now ? (long)o.Crates : 0)
            ))
            .ToListAsync(cancellationToken);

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
        metrics.SetProduction(totals, active);
    }

    /// <summary>The current state of the pin workflows in the war, with the last state that an
    /// upload gave for each structure.</summary>
    private static async Task<PinState> ReadPinStateAsync(
        CustosDbContext db,
        Guid warId,
        CancellationToken cancellationToken
    )
    {
        var structures = await db
            .Structures.AsNoTracking()
            .Where(s => s.WarId == warId)
            .Select(s => new PinStructure(
                s.GuildId,
                s.StructureId,
                s.Label ?? s.GeneratedLabel ?? s.CodeName,
                s.CodeName
            ))
            .ToDictionaryAsync(s => (s.GuildId, s.StructureId), cancellationToken);
        // A structure that an upload adds after the query above is in the next run.
        IEnumerable<T> On<TRow, T>(
            IEnumerable<TRow> rows,
            Func<TRow, (long, Guid)> key,
            Func<PinStructure, TRow, T> create
        ) =>
            rows.Select(r => (Structure: structures.GetValueOrDefault(key(r)), Row: r))
                .Where(r => r.Structure is not null)
                .Select(r => create(r.Structure!, r.Row));

        var tunnels = await db
            .Tunnels.AsNoTracking()
            .Where(t => t.WarId == warId && t.Supplies != null)
            .Select(t => new
            {
                t.GuildId,
                t.StructureId,
                t.Supplies,
            })
            .ToListAsync(cancellationToken);
        var tech = await db
            .StructureTech.AsNoTracking()
            .Where(t => t.WarId == warId)
            .Select(t => new
            {
                t.GuildId,
                t.StructureId,
                t.Version,
                t.Progress,
            })
            .ToListAsync(cancellationToken);
        var entries = await db
            .StockpileEntries.AsNoTracking()
            // A stockpile is in a gauge only with a quantity above 0 of its category.
            .Where(e =>
                e.WarId == warId && e.Category != StockpileReader.LooseItems && e.Quantity > 0
            )
            .Join(
                db.Stockpiles,
                e => new
                {
                    e.GuildId,
                    e.WarId,
                    e.StockpileId,
                },
                s => new
                {
                    s.GuildId,
                    s.WarId,
                    s.StockpileId,
                },
                (e, s) =>
                    new
                    {
                        s.GuildId,
                        s.StructureId,
                        s.Name,
                        e.Category,
                        e.CodeName,
                        e.Quantity,
                    }
            )
            .ToListAsync(cancellationToken);
        var fields = await db
            .Fields.AsNoTracking()
            .Where(f => f.WarId == warId)
            .Select(f => new
            {
                f.GuildId,
                f.StructureId,
                f.Nodes,
            })
            .ToListAsync(cancellationToken);

        return new PinState(
            [
                .. On(
                    tunnels,
                    t => (t.GuildId, t.StructureId),
                    (s, t) => new TunnelSupplies(s, t.Supplies!.Value)
                ),
            ],
            [
                .. On(
                        tech,
                        t => (t.GuildId, t.StructureId),
                        (s, t) => (Structure: s, t.Version, t.Progress)
                    )
                    .SelectMany(t =>
                    {
                        var version = TechVersions.Find(t.Version);
                        return t
                            .Progress.Select((progress, index) => (progress, index))
                            .Where(p => p.progress >= TechWorkflow.Unlocked)
                            .Select(p =>
                                (
                                    t.Structure.GuildId,
                                    t.Structure.CodeName,
                                    Tech: TechVersion.ItemName(version, p.index)
                                )
                            );
                    })
                    .GroupBy(u => u)
                    .Select(g => new TechUnlocks(
                        g.Key.GuildId,
                        g.Key.CodeName,
                        g.Key.Tech,
                        g.Count()
                    )),
            ],
            [
                .. On(
                    entries,
                    e => (e.GuildId, e.StructureId),
                    (s, e) =>
                        new StockpileQuantity(
                            s,
                            e.Name ?? PublicStockpile,
                            e.Category,
                            e.CodeName,
                            e.Quantity
                        )
                ),
            ],
            [.. On(fields, f => (f.GuildId, f.StructureId), (s, f) => new FieldNodes(s, f.Nodes))]
        );
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The server could not record the metrics of the factory batches and the pins."
    )]
    private static partial void LogRecordFailed(ILogger logger, Exception exception);
}
