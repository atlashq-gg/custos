using System.Text.Json.Nodes;
using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Mcp;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Factories;

/// <summary>The count of orders in the queue of each category, in the order of <c>Values</c>,
/// and the orders of the player who uploads.</summary>
internal sealed record FactoryContent(
    IReadOnlyList<short> Orders,
    IReadOnlyList<FactoryEntry> Entries
);

/// <summary>An order of the player who uploads (<c>FactoryEntries</c>).</summary>
/// <param name="Category"><c>QueueIndex</c>: the position of the category in
/// <c>Values</c>.</param>
/// <param name="Seconds"><c>Duration</c>: the seconds left, at most 64800.</param>
/// <param name="Items"><c>CodeNames</c>: the position of the item in the category, for each
/// crate.</param>
internal sealed record FactoryEntry(int Category, int Seconds, IReadOnlyList<int> Items);

/// <summary>The section <c>factory</c> in <c>find_structures</c>. <c>Mine</c> holds the active
/// orders of the caller, or is <c>null</c>.</summary>
internal sealed record FactorySection(
    string? Version,
    int Orders,
    IReadOnlyList<FactoryCategory> Categories,
    DateTimeOffset ObservedAt,
    IReadOnlyList<FactoryOrderSection>? Mine
);

/// <summary>An active order of the caller.</summary>
internal sealed record FactoryOrderSection(
    string Category,
    IReadOnlyList<FactoryOrderItem> Items,
    DateTimeOffset StartedAt,
    DateTimeOffset EstimatedFinishAt
);

/// <summary>An item of an order. The code name and the name are <c>null</c> when the version does
/// not know the item.</summary>
internal sealed record FactoryOrderItem(string? CodeName, string? Name, int Crates);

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
/// <para>
/// The pin also shows the orders of the player who uploads (issue #289). A player has one order
/// in a category at a factory. The workflow keeps one row for each item of an order (<see
/// cref="FactoryOrder"/>), with an estimate of the end from the first sighting.
/// </para>
/// </summary>
internal sealed class FactoryWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    GameCatalog catalog,
    TimeProvider time,
    McpCallContext? call = null,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<FactoryContent>
{
    public const string FreeType = "factory.queues.free";
    public const string MassProduction = "MassProduction";

    private readonly List<FactoryFree> _free = [];
    private readonly List<FactoryOrder> _started = [];
    private Dictionary<Guid, FactoryQueues> _current = [];
    private Dictionary<(Guid StructureId, string Category), List<FactoryOrder>> _orders = [];
    private int _war;

    public override string Name => "factory";

    public override PinSection Section { get; } =
        new(
            "orders is the count of orders in the queues, and free the free places in the queue "
                + "of a category. mine gives the active orders of the caller, with the crates of "
                + "each item. estimated_finish_at comes from the first sighting of the order: the "
                + "pin shows at most 18 hours left, so a longer order ends later.",
            "factories and mass production factories (mpf)"
        );

    public override IReadOnlySet<string> CodeNames => FactoryVersions.CodeNames;

    public override IReadOnlyCollection<string> ClaimedMembers => ["FactoryEntries"];

    public override IReadOnlyList<Type> HistoryEntities =>
        [typeof(FactoryQueuesChange), typeof(FactoryOrder)];

    public override FactoryContent? Read(PinnedItem item) =>
        PinJson.Values(item.Details) is { } orders
            ? new FactoryContent(orders, Entries(item.Details))
            : null;

    private static List<FactoryEntry> Entries(JsonObject details) =>
        [
            .. (details["FactoryEntries"] as JsonArray ?? [])
                .Select(node => PinJson.Required<JsonObject>(node, "the factory entry"))
                .Select(entry => new FactoryEntry(
                    PinJson.Value<int>(entry, "QueueIndex"),
                    PinJson.Value<int>(entry, "Duration"),
                    [
                        .. PinJson
                            .Required<JsonArray>(entry["CodeNames"], "CodeNames")
                            .Select(node =>
                                node is JsonValue value && value.TryGetValue<int>(out var index)
                                    ? index
                                    : throw new GvasFormatException(
                                        "The file has no valid CodeNames."
                                    )
                            ),
                    ]
                )),
        ];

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
        _orders = (
            await db
                .FactoryOrders.Where(o =>
                    o.GuildId == upload.GuildId
                    && o.WarId == upload.WarId
                    && o.UserId == upload.UserId
                    && structureIds.Contains(o.StructureId)
                )
                .ToListAsync(cancellationToken)
        )
            .GroupBy(o => (o.StructureId, o.Category))
            .ToDictionary(
                g => g.Key,
                g => g.Where(o => o.StartedAt == g.Max(x => x.StartedAt)).ToList()
            );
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
        foreach (var entry in content.Entries)
        {
            if (ObserveOrder(context, version, entry) is not { Count: > 0 } started)
                continue;
            _started.AddRange(started);
            await AddPointsAsync(context.Upload, started, cancellationToken);
        }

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

    /// <summary>
    /// Observes an order of the player who uploads. The same items with seconds left that did not
    /// go up are the order of the last sighting: only <see cref="FactoryOrder.LastSeenAt"/> and
    /// <see cref="FactoryOrder.LastSeconds"/> move. Else it is a new order, from this sighting. A
    /// sighting that is not newer than the last one changes nothing.
    /// </summary>
    private List<FactoryOrder> ObserveOrder(
        PinContext context,
        FactoryVersion? version,
        FactoryEntry entry
    )
    {
        var (upload, structureId, _, seenAt) = context;
        var category = FactoryVersion.CategoryName(version, entry.Category);
        var items = entry
            .Items.GroupBy(i => (short)i)
            .Select(g => (Item: g.Key, Crates: (short)g.Count()))
            .OrderBy(i => i.Item)
            .ToList();
        var key = (structureId, category);
        var last = _orders.GetValueOrDefault(key) ?? [];
        if (items.Count == 0 || (last.Count > 0 && seenAt <= last[0].LastSeenAt))
            return [];

        var same =
            last.Count > 0
            && entry.Seconds <= last[0].LastSeconds
            && last.OrderBy(o => o.Item).Select(o => (o.Item, o.Crates)).SequenceEqual(items);
        if (same)
        {
            foreach (var order in last)
            {
                order.LastSeenAt = seenAt;
                order.LastSeconds = entry.Seconds;
            }
            return [];
        }

        List<FactoryOrder> started =
        [
            .. items.Select(i => new FactoryOrder
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                UserId = upload.UserId,
                Category = category,
                StartedAt = seenAt,
                Item = i.Item,
                DiscordUserId = upload.DiscordUserId,
                Version = version?.Id,
                CodeName = FactoryVersion.ItemCodeName(version, entry.Category, i.Item),
                Crates = i.Crates,
                FinishedAt = seenAt.AddSeconds(entry.Seconds),
                LastSeenAt = seenAt,
                LastSeconds = entry.Seconds,
                UploadId = upload.UploadId,
            }),
        ];
        db.FactoryOrders.AddRange(started);
        _orders[key] = started;
        return started;
    }

    /// <summary>Adds the crates of a new order to the production board of the player, in total
    /// and for its category. An upload without a Discord user ID gives no points.</summary>
    private async Task AddPointsAsync(
        Upload upload,
        List<FactoryOrder> started,
        CancellationToken cancellationToken
    )
    {
        if (upload.DiscordUserId is not { } userId)
            return;

        var crates = started.Sum(o => o.Crates);
        foreach (var category in (string?[])[null, started[0].Category])
            await Leaderboard.AddPointsAsync(
                db,
                upload.GuildId,
                userId,
                Leaderboard.BoardKey(LeaderboardBoard.Production, category),
                crates,
                upload.ReceivedAt,
                cancellationToken
            );
    }

    /// <summary>Counts the crates of the new orders, after the commit, and publishes the free
    /// places.</summary>
    public override Task PublishAsync(Upload upload, CancellationToken cancellationToken)
    {
        foreach (var order in _started)
        {
            metrics.ProductionCrate(
                order.GuildId,
                _war,
                order.Category,
                order.CodeName,
                ProductionStage.Started,
                order.Crates
            );
        }

        return audience is null || publisher is null || _free.Count == 0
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
        var mine = await MineAsync(warId, guilds, ids, cancellationToken);

        return rows.Where(f => keys.Contains((f.GuildId, f.StructureId)))
            .ToDictionary(
                f => f.StructureId,
                object (f) => ToSection(f, mine.GetValueOrDefault((f.GuildId, f.StructureId)))
            );
    }

    /// <summary>The orders of the caller that are active by their estimate, by guild and
    /// structure. Empty without a caller.</summary>
    private async Task<
        Dictionary<(long GuildId, Guid StructureId), List<FactoryOrderSection>>
    > MineAsync(Guid warId, List<long> guilds, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (call?.CallerId is not { } callerId)
            return [];

        var caller = (long)callerId;
        var now = time.GetUtcNow();
        var rows = await db
            .FactoryOrders.AsNoTracking()
            .Where(o =>
                o.WarId == warId
                && guilds.Contains(o.GuildId)
                && ids.Contains(o.StructureId)
                && o.DiscordUserId == caller
                && o.FinishedAt > now
            )
            .ToListAsync(cancellationToken);

        return rows.GroupBy(o => (o.GuildId, o.StructureId))
            .ToDictionary(
                g => g.Key,
                g =>
                    g.GroupBy(o => (o.Category, o.StartedAt))
                        .OrderBy(o => o.Key.StartedAt)
                        .Select(order => new FactoryOrderSection(
                            order.Key.Category,
                            [
                                .. order
                                    .OrderBy(o => o.Item)
                                    .Select(o => new FactoryOrderItem(
                                        o.CodeName,
                                        o.CodeName is null ? null : catalog.DisplayName(o.CodeName),
                                        o.Crates
                                    )),
                            ],
                            order.Key.StartedAt,
                            order.First().FinishedAt
                        ))
                        .ToList()
            );
    }

    /// <summary>The categories in the version of the row, never in the newest version.</summary>
    private static FactorySection ToSection(
        FactoryQueues row,
        IReadOnlyList<FactoryOrderSection>? mine
    ) =>
        new(
            row.Version,
            row.Orders.Sum(o => o),
            Categories(FactoryVersions.Find(row.Version), row.Orders),
            row.ObservedAt,
            mine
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
