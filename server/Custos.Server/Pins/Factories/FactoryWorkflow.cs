using System.Text.Json.Nodes;
using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Mcp;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Factories;

/// <summary>The count of batches in the queue of each category, in the order of <c>Values</c>,
/// and the batches of the player who uploads.</summary>
internal sealed record FactoryContent(
    IReadOnlyList<short> Batches,
    IReadOnlyList<FactoryEntry> Entries
);

/// <summary>A batch of the player who uploads (<c>FactoryEntries</c>).</summary>
/// <param name="Category"><c>QueueIndex</c>: the position of the category in
/// <c>Values</c>.</param>
/// <param name="Seconds"><c>Duration</c>: the seconds left, at most 64800.</param>
/// <param name="Items"><c>CodeNames</c>: the position of the item in the category, for each
/// crate.</param>
internal sealed record FactoryEntry(int Category, int Seconds, IReadOnlyList<int> Items);

/// <summary>The section <c>factory</c> in <c>find_structures</c>. <c>Mine</c> holds the active
/// batches of the caller, or is <c>null</c>.</summary>
internal sealed record FactorySection(
    string? Version,
    int Batches,
    IReadOnlyList<FactoryCategory> Categories,
    DateTimeOffset ObservedAt,
    IReadOnlyList<FactoryBatchSection>? Mine
);

/// <summary>An active batch of the caller.</summary>
internal sealed record FactoryBatchSection(
    string Category,
    IReadOnlyList<FactoryBatchItem> Items,
    DateTimeOffset StartedAt,
    DateTimeOffset EstimatedFinishAt
);

/// <summary>An item of a batch. The code name and the name are <c>null</c> when the version does
/// not know the item.</summary>
internal sealed record FactoryBatchItem(string? CodeName, string? Name, int Crates);

/// <summary>The queue of one category. <see cref="Free"/> is <c>null</c> without a
/// version.</summary>
internal sealed record FactoryCategory(string Name, int Batches, int? Free);

/// <summary>A sighting of the queues of a Mass Production Factory that gives an event.</summary>
internal sealed record FactoryFree(
    Guid StructureId,
    FactoryVersion Version,
    IReadOnlyList<short> Batches,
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
/// batches in the queue of each category, in <c>Values</c>. It keeps the current queues and one
/// history row for each change, with the version of the factory (<see cref="FactoryVersions"/>).
/// Thus the history gives the use of a factory over time. When the server has a broker, it
/// publishes <see cref="FreeType"/> for each Mass Production Factory with a known version in each
/// upload that is not stale, also the first sighting and an unchanged state (issue #261).
/// <para>
/// The pin also shows the batches of the player who uploads (issue #289). A player has one batch
/// in a category at a factory. The workflow keeps one row for each item of a batch (<see
/// cref="FactoryBatch"/>), with an estimate of the end from the first sighting.
/// </para>
/// </summary>
internal sealed class FactoryWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    GameCatalog catalog,
    TimeProvider time,
    McpCallContext? call = null,
    EventAudience? audience = null,
    EventPublisher? publisher = null,
    ProductionRequests? requests = null,
    IRequestEvents? requestEvents = null
) : PinWorkflow<FactoryContent>
{
    public const string FreeType = "factory.queues.free";
    public const string MassProduction = "MassProduction";

    private readonly List<FactoryFree> _free = [];
    private readonly List<RequestOutcome> _requests = [];
    private Dictionary<Guid, FactoryQueues> _current = [];
    private Dictionary<(Guid StructureId, string Category), List<FactoryBatch>> _batches = [];
    private int _war;

    public override string Name => "factory";

    public override PinSection Section { get; } =
        new(
            "batches is the count of batches in the queues, and free the free places in the queue "
                + "of a category. mine gives the active batches of the caller, with the crates of "
                + "each item. estimated_finish_at comes from the first sighting of the batch: the "
                + "pin shows at most 18 hours left, so a longer batch ends later.",
            "factories and mass production factories (mpf)"
        );

    public override IReadOnlySet<string> CodeNames => FactoryVersions.CodeNames;

    public override IReadOnlyCollection<string> ClaimedMembers => ["FactoryEntries"];

    public override IReadOnlyList<Type> HistoryEntities =>
        [typeof(FactoryQueuesChange), typeof(FactoryBatch)];

    public override FactoryContent? Read(PinnedItem item) =>
        PinJson.Values(item.Details) is { } batches
            ? new FactoryContent(batches, Entries(item.Details))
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
        _batches = (
            await db
                .FactoryBatches.Where(o =>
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
        var batches = content.Batches.ToArray();
        var version = FactoryVersions.Select(item.CodeName, batches.Length, _war);
        if (version is null)
            metrics.UnknownVersion(Name);
        foreach (var entry in content.Entries)
        {
            if (ObserveBatch(context, version, entry) is not { Count: > 0 } started)
                continue;
            await AddPointsAsync(context.Upload, started, cancellationToken);
            if (
                requests is not null
                && IsFullQueue(item.CodeName, version, entry, started)
                && await requests.CountAsync(upload, _war, started[0], cancellationToken)
                    is { } counted
            )
                _requests.Add(counted);
        }

        var hash = Observations.Hash($"{version?.Id}\n{string.Join(',', batches)}");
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
            _free.Add(new FactoryFree(structureId, version, batches, seenAt));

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
                    Batches = batches,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            current.Version = version?.Id;
            current.Batches = batches;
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
                Batches = batches,
            }
        );
    }

    /// <summary>
    /// Observes a batch of the player who uploads. The same items with seconds left that did not
    /// go up are the batch of the last sighting: only <see cref="FactoryBatch.LastSeenAt"/> and
    /// <see cref="FactoryBatch.LastSeconds"/> move. Else it is a new batch, from this sighting. A
    /// sighting that is not newer than the last one changes nothing.
    /// </summary>
    private List<FactoryBatch> ObserveBatch(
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
        var last = _batches.GetValueOrDefault(key) ?? [];
        if (items.Count == 0 || (last.Count > 0 && seenAt <= last[0].LastSeenAt))
            return [];

        var same =
            last.Count > 0
            && entry.Seconds <= last[0].LastSeconds
            && last.OrderBy(o => o.Item).Select(o => (o.Item, o.Crates)).SequenceEqual(items);
        if (same)
        {
            foreach (var batch in last)
            {
                batch.LastSeenAt = seenAt;
                batch.LastSeconds = entry.Seconds;
            }
            return [];
        }

        List<FactoryBatch> started =
        [
            .. items.Select(i => new FactoryBatch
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
        db.FactoryBatches.AddRange(started);
        _batches[key] = started;
        return started;
    }

    /// <summary>A full queue of a production request (issue #290): a batch of a Mass Production
    /// Factory with the crates of a full batch of one known item.</summary>
    private static bool IsFullQueue(
        string codeName,
        FactoryVersion? version,
        FactoryEntry entry,
        List<FactoryBatch> started
    ) =>
        codeName == MassProduction
        && version is not null
        && entry.Category < version.Categories.Count
        && started is [{ CodeName: not null } batch]
        && batch.Crates == version.FullBatch(entry.Category);

    /// <summary>Adds the crates of a new batch to the production board of the player, in total
    /// and for its category. An upload without a Discord user ID gives no points.</summary>
    private async Task AddPointsAsync(
        Upload upload,
        List<FactoryBatch> started,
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

    /// <summary>Publishes the free places and the counted queues of the requests, after the
    /// commit.</summary>
    public override async Task PublishAsync(Upload upload, CancellationToken cancellationToken)
    {
        if (requestEvents is not null)
            await requestEvents.PublishAsync(
                upload.GuildId,
                upload.ReceivedAt,
                _requests,
                null,
                cancellationToken
            );
        if (audience is null || publisher is null || _free.Count == 0)
            return;
        await audience.PublishAsync(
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

    /// <summary>The batches of the caller that are active by their estimate, by guild and
    /// structure. Empty without a caller.</summary>
    private async Task<
        Dictionary<(long GuildId, Guid StructureId), List<FactoryBatchSection>>
    > MineAsync(Guid warId, List<long> guilds, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (call?.CallerId is not { } callerId)
            return [];

        var caller = (long)callerId;
        var now = time.GetUtcNow();
        var rows = await db
            .FactoryBatches.AsNoTracking()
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
                        .Select(batch => new FactoryBatchSection(
                            batch.Key.Category,
                            [
                                .. batch
                                    .OrderBy(o => o.Item)
                                    .Select(o => new FactoryBatchItem(
                                        o.CodeName,
                                        o.CodeName is null ? null : catalog.DisplayName(o.CodeName),
                                        o.Crates
                                    )),
                            ],
                            batch.Key.StartedAt,
                            batch.First().FinishedAt
                        ))
                        .ToList()
            );
    }

    /// <summary>The categories in the version of the row, never in the newest version.</summary>
    private static FactorySection ToSection(
        FactoryQueues row,
        IReadOnlyList<FactoryBatchSection>? mine
    ) =>
        new(
            row.Version,
            row.Batches.Sum(o => o),
            Categories(FactoryVersions.Find(row.Version), row.Batches),
            row.ObservedAt,
            mine
        );

    private static List<FactoryCategory> Categories(
        FactoryVersion? version,
        IReadOnlyList<short> batches
    ) =>
        [
            .. batches.Select(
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
        var categories = Categories(free.Version, free.Batches);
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
