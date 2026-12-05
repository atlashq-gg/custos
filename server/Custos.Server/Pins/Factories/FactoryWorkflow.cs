using Custos.Server.Events;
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

/// <summary>A sighting of the queues of a Mass Production Factory that gives an event.</summary>
internal sealed record FactoryFree(
    Guid StructureId,
    FactoryVersion Version,
    IReadOnlyList<short> Orders,
    DateTimeOffset ObservedAt
);

/// <summary>The data of <see cref="FactoryWorkflow.FreeType"/>.</summary>
internal sealed record FactoryFreeData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StructureId,
    string StructureLabel,
    int War,
    string Version,
    IReadOnlyList<FactoryCategory> Categories,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// The production queues of a Factory or a Mass Production Factory (issue #218): the count of
/// orders in the queue of each category, in <c>Values</c>. It keeps the current queues and one
/// history row for each change, with the version of the factory (<see cref="FactoryVersions"/>).
/// Thus the history gives the use of a factory over time. When the server has a broker, it
/// publishes <see cref="FreeType"/> for each Mass Production Factory with a known version in each
/// upload that is not stale, also the first sighting and an unchanged state (issue #261).
/// </summary>
internal sealed class FactoryWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<FactoryContent>
{
    public const string FreeType = "factory.queues.free";
    public const string MassProduction = "MassProduction";

    private readonly List<FactoryFree> _free = [];
    private Dictionary<Guid, FactoryQueues> _current = [];
    private int _war;

    public override string Name => "factory";

    public override PinSection Section { get; } =
        new(
            "orders is the count of orders in the queues, and free the free places in the queue "
                + "of a category.",
            "factories and mass production factories (mpf)"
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
        var observation = Observations.Compare(
            current?.LastSeenAt,
            current?.ContentHash,
            seenAt,
            hash
        );

        // Each refresh of the pin announces the free places, also an unchanged state.
        if (
            observation != Observation.Stale
            && item.CodeName == MassProduction
            && version is not null
        )
            _free.Add(new FactoryFree(structureId, version, orders, seenAt));

        switch (observation)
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

    public override Task PublishAsync(Upload upload, CancellationToken cancellationToken) =>
        audience is null || publisher is null || _free.Count == 0
            ? Task.CompletedTask
            : audience.PublishAsync(
                upload,
                _free.Select(f => f.StructureId),
                found =>
                {
                    foreach (var reader in found.Readers)
                    foreach (var free in _free)
                        Publish(upload, found, reader, free);
                    return Task.CompletedTask;
                },
                cancellationToken
            );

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
    private static FactorySection ToSection(FactoryQueues row) =>
        new(
            row.Version,
            row.Orders.Sum(o => o),
            Categories(FactoryVersions.Find(row.Version), row.Orders),
            row.ObservedAt
        );

    private static List<FactoryCategory> Categories(
        FactoryVersion? version,
        IReadOnlyList<short> orders
    ) =>
        [
            .. orders.Select(
                (count, i) =>
                    new FactoryCategory(
                        FactoryVersion.CategoryName(version, i),
                        count,
                        version is null ? null : Math.Max(0, version.QueueSize - count)
                    )
            ),
        ];

    private void Publish(Upload upload, Audience found, EventReader reader, FactoryFree free)
    {
        var label = found.Label(reader, free.StructureId);
        var categories = Categories(free.Version, free.Orders);
        var open = categories.Where(c => c.Free > 0).Select(c => $"{c.Name} {c.Free}").ToList();
        var text = open.Count == 0 ? "no free places" : $"free places: {string.Join(", ", open)}";
        publisher!.Publish(
            FreeType,
            upload.ReceivedAt,
            new FactoryFreeData(
                reader.Policy,
                new EventMessage(
                    $"{label}: {text}",
                    $"factory:{free.StructureId}",
                    EventMessage.AlertKind
                ),
                reader.Id,
                found.OriginId,
                free.StructureId.ToString(),
                label,
                found.War,
                free.Version.Id,
                categories,
                free.ObservedAt
            )
        );
    }
}
