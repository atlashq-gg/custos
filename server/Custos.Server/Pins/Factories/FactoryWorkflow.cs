using Custos.Server.MapData;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Factories;

/// <summary>The count of orders in the queue of each category, in the order of
/// <c>Values</c>.</summary>
internal sealed record FactoryContent(IReadOnlyList<short> Orders);

/// <summary>The section <c>factory</c> in <c>find_structures</c>.</summary>
internal sealed record FactorySection(
    string? Version,
    int Orders,
    IReadOnlyList<FactoryCategory> Categories,
    DateTimeOffset ObservedAt
);

/// <summary>The queue of one category. <see cref="Free"/> is <c>null</c> without a
/// version.</summary>
internal sealed record FactoryCategory(string Name, int Orders, int? Free);

/// <summary>
/// The production queues of a Factory or a Mass Production Factory (issue #218): the count of
/// orders in the queue of each category, in <c>Values</c>. It keeps the current queues and one
/// history row for each change, with the version of the factory (<see cref="FactoryVersions"/>).
/// Thus the history gives the use of a factory over time. It publishes no event.
/// </summary>
internal sealed class FactoryWorkflow(CustosDbContext db, ServerMetrics metrics)
    : PinWorkflow<FactoryContent>
{
    private Dictionary<Guid, FactoryQueues> _current = [];
    private int _war;

    public override string Name => "factory";

    public override PinSection Section { get; } =
        new(
            "orders is the count of orders in all queues. categories gives each production "
                + "category with the orders in its queue, and free gives the free places in the "
                + "queue. A factory with 0 orders is not in use. version is the factory version.",
            "factories and mass production factories"
        );

    public override IReadOnlySet<string> CodeNames => FactoryVersions.CodeNames;

    public override IReadOnlyList<Type> HistoryEntities => [typeof(FactoryQueuesChange)];

    public override FactoryContent? Read(PinnedItem item) =>
        PinJson.Values(item.Details) is { } orders ? new FactoryContent(orders) : null;

    public override async Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    )
    {
        _war = await db
            .Wars.Where(w => w.WarId == upload.WarId)
            .Select(w => w.WarNumber)
            .SingleAsync(cancellationToken);
        _current = await db
            .FactoryQueues.Where(f =>
                f.GuildId == upload.GuildId
                && f.WarId == upload.WarId
                && structureIds.Contains(f.StructureId)
            )
            .ToDictionaryAsync(f => f.StructureId, cancellationToken);
    }

    public override async Task ObserveAsync(
        PinContext context,
        FactoryContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var orders = content.Orders.ToArray();
        var version = FactoryVersions.Select(item.CodeName, orders.Length, _war);
        if (version is null)
            metrics.UnknownVersion(Name);
        var hash = Observations.Hash($"{version?.Id}\n{string.Join(',', orders)}");
        var current = _current.GetValueOrDefault(structureId);

        switch (Observations.Compare(current?.LastSeenAt, current?.ContentHash, seenAt, hash))
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                current!.LastSeenAt = seenAt;
                await db
                    .FactoryQueuesChanges.Where(c =>
                        c.GuildId == upload.GuildId
                        && c.WarId == upload.WarId
                        && c.StructureId == structureId
                        && c.ObservedAt == current.ObservedAt
                    )
                    .ExecuteUpdateAsync(
                        c => c.SetProperty(x => x.LastSeenAt, seenAt),
                        cancellationToken
                    );
                return;
        }

        if (current is null)
        {
            db.FactoryQueues.Add(
                new FactoryQueues
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Version = version?.Id,
                    Orders = orders,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            current.Version = version?.Id;
            current.Orders = orders;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.FactoryQueuesChanges.Add(
            new FactoryQueuesChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Version = version?.Id,
                Orders = orders,
            }
        );
    }

    public override async Task<IReadOnlyDictionary<Guid, object>> SectionsAsync(
        Guid warId,
        IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
        CancellationToken cancellationToken
    )
    {
        var guilds = structures.Select(s => s.GuildId).Distinct().ToList();
        var ids = structures.Select(s => s.StructureId).ToList();
        var keys = structures.ToHashSet();
        var rows = await db
            .FactoryQueues.AsNoTracking()
            .Where(f =>
                f.WarId == warId && guilds.Contains(f.GuildId) && ids.Contains(f.StructureId)
            )
            .ToListAsync(cancellationToken);

        return rows.Where(f => keys.Contains((f.GuildId, f.StructureId)))
            .ToDictionary(f => f.StructureId, object (f) => ToSection(f));
    }

    /// <summary>The categories in the version of the row, never in the newest version.</summary>
    private static FactorySection ToSection(FactoryQueues row)
    {
        var version = FactoryVersions.Find(row.Version);
        return new FactorySection(
            row.Version,
            row.Orders.Sum(o => o),
            [
                .. row.Orders.Select(
                    (orders, i) =>
                        new FactoryCategory(
                            FactoryVersion.CategoryName(version, i),
                            orders,
                            version is null ? null : Math.Max(0, version.QueueSize - orders)
                        )
                ),
            ],
            row.ObservedAt
        );
    }
}
