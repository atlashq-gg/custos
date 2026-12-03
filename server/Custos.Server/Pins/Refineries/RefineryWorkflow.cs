using System.Text.Json;
using System.Text.Json.Nodes;
using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Mcp;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Refineries;

/// <summary>An order or an output of a refinery.</summary>
/// <param name="Kind"><c>order</c> (<c>RefineryOrders</c>) or <c>storage</c>
/// (<c>RefineryStorages</c>).</param>
/// <param name="Recipe"><c>Index</c>: the position of the recipe in the version.</param>
/// <param name="SquadId">The squad of the access level of the slot, or <c>null</c> for a personal
/// slot.</param>
/// <param name="Source">The source material that is left. Only for an order.</param>
/// <param name="Refined">The refined material that is ready to collect. For a squad, the shared
/// output of the squad.</param>
/// <param name="Seconds">The time left in seconds (<c>Duration</c>). Only for an order.</param>
internal sealed record RefinerySlot(
    string Kind,
    int Recipe,
    int? SquadId,
    int? Source,
    int Refined,
    int? Seconds
);

/// <summary>The orders and the outputs that one player sees at a refinery.</summary>
/// <param name="SquadId">The squad of the queue of the player
/// (<c>RefineryOrderAccessLevel</c>), or <c>null</c> for a personal queue.</param>
/// <param name="Slots">The orders, then the output slots.</param>
internal sealed record RefineryContent(int? SquadId, IReadOnlyList<RefinerySlot> Slots);

/// <summary>The section <c>refinery</c> in <c>find_structures</c>.</summary>
/// <param name="Mine">The active orders of the caller, or <c>null</c>.</param>
/// <param name="Outputs">Each squad output, and the personal output of the caller.</param>
internal sealed record RefinerySection(
    RefineryMine? Mine,
    IReadOnlyList<RefineryOutputSection> Outputs
);

internal sealed record RefineryMine(
    string Access,
    int? SquadId,
    DateTimeOffset ObservedAt,
    IReadOnlyList<RefineryOrderSection> Orders
);

internal sealed record RefineryOrderSection(
    int Recipe,
    string? SourceCodeName,
    string? SourceName,
    string? RefinedCodeName,
    string? RefinedName,
    int SourceLeft,
    int SourceLeftNow,
    int? SourceLimit,
    int SecondsLeft,
    DateTimeOffset EstimatedFinishAt
);

internal sealed record RefineryOutputSection(
    string Access,
    int? SquadId,
    DateTimeOffset ObservedAt,
    IReadOnlyList<RefineryOutputSlot> Slots
);

internal sealed record RefineryOutputSlot(
    int Recipe,
    string? SourceCodeName,
    string? SourceName,
    string? RefinedCodeName,
    string? RefinedName,
    int Pending,
    int PendingNow,
    int Refined,
    int RefinedNow,
    int? Limit,
    bool Full,
    bool FullNow
);

/// <summary>An output slot at its limit.</summary>
internal sealed record RefineryFull(
    Guid StructureId,
    RefinerySlot Slot,
    long? DiscordUserId,
    RefineryRecipe Recipe,
    int Limit,
    DateTimeOffset ObservedAt
);

/// <summary>The data of <see cref="RefineryWorkflow.FullType"/>.</summary>
internal sealed record RefineryFullData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StructureId,
    string StructureLabel,
    int War,
    string Access,
    int? SquadId,
    string? UserId,
    string RefinedCodeName,
    int Refined,
    int Limit,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// The orders and the outputs of a refinery (issue #217). A player has one queue at a refinery:
/// of a squad, or personal (<c>RefineryOrderAccessLevel</c>). The input of the queue is the
/// player's own, also in a squad queue, but the output of a squad queue is shared by the squad.
/// The pin also shows output slots (<c>RefineryStorages</c>), each with its own access level.
/// The workflow keeps one row for each player at each refinery, and one history row for each
/// change, with the version of the refinery (<see cref="RefineryVersions"/>). When the server
/// has a broker, it publishes <see cref="FullType"/> for each full output slot in each upload that
/// is not stale, also the first sighting and an unchanged state: a full output stops the queue
/// until a player collects it.
/// </summary>
internal sealed class RefineryWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    GameCatalog catalog,
    TimeProvider time,
    McpCallContext? call = null,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<RefineryContent>
{
    public const string FullType = "refinery.output.full";

    /// <summary>The JSON of the slots in the tables.</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly List<RefineryFull> _full = [];
    private Dictionary<(Guid, string), RefineryQueue> _current = [];
    private int _war;

    public override string Name => "refinery";

    public override PinSection Section { get; } =
        new(
            "mine gives the active orders of the caller: source_left is the source that the "
                + "caller's last upload showed, and source_left_now an estimate now. source_limit "
                + "is the most that one player can put in. outputs gives each squad output and the "
                + "personal output of the caller. observed_at is the last upload of the output. "
                + "For each recipe, pending is the input of all its players at their last uploads, "
                + "and refined the output that the last upload showed; pending_now and "
                + "refined_now are estimates now. The inputs run in parallel, and a full output "
                + "(refined at limit) stops them until a player collects it.",
            "refinery queues and outputs"
        );

    public override IReadOnlySet<string> CodeNames => RefineryVersions.CodeNames;

    public override IReadOnlyList<Type> HistoryEntities =>
        [typeof(RefineryQueueChange), typeof(RefinerySubmission)];

    /// <summary>A pin without <c>RefineryOrderAccessLevel</c> gives nothing.</summary>
    public override RefineryContent? Read(PinnedItem item)
    {
        if (item.Details["RefineryOrderAccessLevel"] is not JsonObject access)
            return null;

        var squadId = Squad(access);
        List<RefinerySlot> slots =
        [
            .. (item.Details["RefineryOrders"] as JsonArray ?? [])
                .Select(node => PinJson.Required<JsonObject>(node, "the refinery order"))
                .Select(order => new RefinerySlot(
                    "order",
                    PinJson.Value<int>(order, "Index"),
                    squadId,
                    PinJson.Value<int>(order, "Source"),
                    PinJson.Value<int>(order, "Refined"),
                    PinJson.Value<int>(order, "Duration")
                )),
            .. (item.Details["RefineryStorages"] as JsonArray ?? [])
                .Select(node => PinJson.Required<JsonObject>(node, "the refinery storage"))
                .Select(storage => new RefinerySlot(
                    "storage",
                    PinJson.Value<int>(storage, "Index"),
                    Squad(PinJson.Required<JsonObject>(storage["AccessLevel"], "AccessLevel")),
                    null,
                    PinJson.Value<int>(storage, "Refined"),
                    null
                )),
        ];
        return new RefineryContent(squadId, slots);
    }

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
            .RefineryQueues.Where(r =>
                r.GuildId == upload.GuildId
                && r.WarId == upload.WarId
                && r.UserId == upload.UserId
                && structureIds.Contains(r.StructureId)
            )
            .ToDictionaryAsync(r => (r.StructureId, r.UserId), cancellationToken);
    }

    public override async Task ObserveAsync(
        PinContext context,
        RefineryContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var version = RefineryVersions.Select(item.CodeName, _war);
        if (version is null)
            metrics.UnknownVersion(Name);
        var slots = JsonSerializer.Serialize(content.Slots, Json);
        var hash = Observations.Hash($"{version?.Id}\n{content.SquadId}\n{slots}");
        var current = _current.GetValueOrDefault((structureId, upload.UserId));

        // Most refineries have no queue of the uploader. Keep a queue only when it has slots.
        if (current is null && content.Slots.Count == 0)
            return;

        var observation = Observations.Compare(
            current?.LastSeenAt,
            current?.ContentHash,
            seenAt,
            hash
        );
        if (observation == Observation.Stale)
            return;
        if (version is not null)
            AddFull(structureId, version, content, upload.DiscordUserId, seenAt);

        if (observation == Observation.Seen)
        {
            current!.LastSeenAt = seenAt;
            await db
                .RefineryQueueChanges.Where(c =>
                    c.GuildId == upload.GuildId
                    && c.WarId == upload.WarId
                    && c.StructureId == structureId
                    && c.UserId == upload.UserId
                    && c.ObservedAt == current.ObservedAt
                )
                .ExecuteUpdateAsync(
                    c => c.SetProperty(x => x.LastSeenAt, seenAt),
                    cancellationToken
                );
            return;
        }

        AddSubmissions(context, version, content, current);
        if (current is null)
        {
            db.RefineryQueues.Add(
                new RefineryQueue
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    UserId = upload.UserId,
                    DiscordUserId = upload.DiscordUserId,
                    SquadId = content.SquadId,
                    Version = version?.Id,
                    Slots = slots,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            current.DiscordUserId = upload.DiscordUserId ?? current.DiscordUserId;
            current.SquadId = content.SquadId;
            current.Version = version?.Id;
            current.Slots = slots;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.RefineryQueueChanges.Add(
            new RefineryQueueChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                UserId = upload.UserId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                SquadId = content.SquadId,
                Version = version?.Id,
                Slots = slots,
            }
        );
    }

    public override Task PublishAsync(Upload upload, CancellationToken cancellationToken) =>
        audience is null || publisher is null || _full.Count == 0
            ? Task.CompletedTask
            : audience.PublishAsync(
                upload,
                _full.Select(f => f.StructureId),
                found =>
                {
                    foreach (var reader in found.Readers)
                    foreach (var full in _full)
                        Publish(upload, found, reader, full);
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
        var rows = (
            await db
                .RefineryQueues.AsNoTracking()
                .Where(r =>
                    r.WarId == warId && guilds.Contains(r.GuildId) && ids.Contains(r.StructureId)
                )
                .ToListAsync(cancellationToken)
        )
            .Where(r => keys.Contains((r.GuildId, r.StructureId)))
            .ToList();
        var caller = (long?)call?.CallerId;
        var now = time.GetUtcNow();

        return rows.GroupBy(r => r.StructureId)
            .ToDictionary(g => g.Key, object (g) => ToSection([.. g], caller, now));
    }

    /// <summary>The most that a slot holds, or <c>null</c> for a recipe that the version does
    /// not know.</summary>
    internal static int? Limit(RefineryVersion? version, int recipe) =>
        version?.Recipe(recipe)?.Limit;

    /// <summary>
    /// The source material that the player put in each order since the last sighting. <see
    /// cref="RefinerySubmission.Submitted"/> is the rise of the source: at least. <see
    /// cref="RefinerySubmission.Estimated"/> also counts the source that the queue used: the
    /// source of the last sighting goes down in proportion to the time against its seconds left,
    /// to 0 after that time. A queue with a full output, or an order with the same source and
    /// seconds left, stopped: it used nothing.
    /// </summary>
    private void AddSubmissions(
        PinContext context,
        RefineryVersion? version,
        RefineryContent content,
        RefineryQueue? current
    )
    {
        var (upload, structureId, _, seenAt) = context;
        var before = current is null ? [] : Orders(Slots(current.Slots));
        var elapsed = current is null ? TimeSpan.Zero : seenAt - current.LastSeenAt;
        foreach (var (recipe, order) in Orders(content.Slots))
        {
            var source = order.Source ?? 0;
            var earlier = before.GetValueOrDefault(recipe);
            var submitted = Math.Max(0, source - (earlier?.Source ?? 0));
            var estimated = Math.Max(submitted, source - Left(earlier, order, version, elapsed));
            if (estimated > 0)
                db.RefinerySubmissions.Add(
                    new RefinerySubmission
                    {
                        GuildId = upload.GuildId,
                        WarId = upload.WarId,
                        StructureId = structureId,
                        UserId = upload.UserId,
                        ObservedAt = seenAt,
                        Recipe = recipe,
                        DiscordUserId = upload.DiscordUserId,
                        SquadId = content.SquadId,
                        Version = version?.Id,
                        SourceCodeName = version?.Recipe(recipe)?.Source,
                        PreviousSeenAt = current?.LastSeenAt,
                        Submitted = submitted,
                        Estimated = estimated,
                        UploadId = upload.UploadId,
                    }
                );
        }
    }

    /// <summary>The source of an earlier order that is left after the time, when the queue ran
    /// without a stop.</summary>
    private static int Left(
        RefinerySlot? earlier,
        RefinerySlot order,
        RefineryVersion? version,
        TimeSpan elapsed
    )
    {
        if (earlier?.Source is not > 0)
            return 0;
        var stopped =
            earlier.Refined >= Limit(version, earlier.Recipe)
            || (earlier.Source == order.Source && earlier.Seconds == order.Seconds);
        if (stopped)
            return earlier.Source.Value;
        if (earlier.Seconds is not > 0)
            return 0;
        var rest = Math.Max(0, 1 - elapsed.TotalSeconds / earlier.Seconds.Value);
        return (int)Math.Ceiling(earlier.Source.Value * rest);
    }

    /// <summary>The orders, by recipe.</summary>
    private static Dictionary<int, RefinerySlot> Orders(IEnumerable<RefinerySlot> slots) =>
        slots.Where(s => s.Kind == "order").DistinctBy(s => s.Recipe).ToDictionary(s => s.Recipe);

    private static IReadOnlyList<RefinerySlot> Slots(string json) =>
        JsonSerializer.Deserialize<List<RefinerySlot>>(json, Json) ?? [];

    /// <summary>Each full output slot.</summary>
    private void AddFull(
        Guid structureId,
        RefineryVersion version,
        RefineryContent content,
        long? discordUserId,
        DateTimeOffset seenAt
    )
    {
        foreach (var slot in content.Slots)
            if (
                version.Recipe(slot.Recipe) is { } recipe
                && Limit(version, slot.Recipe) is { } limit
                && slot.Refined >= limit
            )
                _full.Add(
                    new RefineryFull(structureId, slot, discordUserId, recipe, limit, seenAt)
                );
    }

    private static string Access(int? squadId) => squadId is null ? "personal" : "squad";

    /// <summary>The squad of an access level, or <c>null</c> for a personal access
    /// level.</summary>
    private static int? Squad(JsonObject access) =>
        PinJson.Value<string>(access, "Level").EndsWith("::Squad", StringComparison.Ordinal)
            ? PinJson.Value<int>(access, "SquadId")
            : null;

    /// <summary>
    /// The section of one refinery. Each squad output takes the refined material of the newest
    /// upload of its players, and the inputs of all its players. The personal output is the
    /// caller's only: a player sees no personal slot of another player. The rows are read with
    /// their own versions.
    /// </summary>
    private RefinerySection ToSection(
        IReadOnlyList<RefineryQueue> rows,
        long? caller,
        DateTimeOffset now
    )
    {
        var mine = caller is null ? null : rows.FirstOrDefault(r => r.DiscordUserId == caller);
        var slots = rows.SelectMany(row => Slots(row.Slots).Select(slot => (Row: row, Slot: slot)))
            .Where(p => p.Slot.SquadId is not null || p.Row == mine)
            .ToList();

        List<RefineryOutputSection> outputs = [];
        Dictionary<(int? SquadId, int Recipe, RefineryQueue Row), int> left = [];
        foreach (var output in slots.GroupBy(p => p.Slot.SquadId))
        {
            var at = output.Max(p => p.Row.LastSeenAt);
            List<RefineryOutputSlot> recipes = [];
            foreach (var recipe in output.GroupBy(p => p.Slot.Recipe).OrderBy(g => g.Key))
            {
                var newest = recipe.MaxBy(p => p.Row.LastSeenAt);
                var version = RefineryVersions.Find(newest.Row.Version);
                var known = version?.Recipe(recipe.Key);
                var limit = Limit(version, recipe.Key);
                var refined = recipe.Where(p => p.Row == newest.Row).Max(p => p.Slot.Refined);
                var orders = recipe
                    .Where(p => p.Slot.Kind == "order" && p.Slot.Source > 0)
                    .ToList();
                var estimate = RefineryEstimates.Estimate(
                    [
                        .. orders.Select(p => new RefineryInput(
                            p.Slot.Source!.Value,
                            p.Slot.Seconds ?? 0,
                            p.Row.LastSeenAt
                        )),
                    ],
                    refined,
                    newest.Row.LastSeenAt,
                    known?.Ratio ?? 1,
                    limit,
                    now
                );
                for (var n = 0; n < orders.Count; n++)
                    left[(output.Key, recipe.Key, orders[n].Row)] = estimate.Left[n];
                recipes.Add(
                    new RefineryOutputSlot(
                        recipe.Key,
                        known?.Source,
                        known is null ? null : catalog.DisplayName(known.Source),
                        known?.Refined,
                        known is null ? null : catalog.DisplayName(known.Refined),
                        orders.Sum(p => p.Slot.Source!.Value),
                        estimate.Pending,
                        refined,
                        estimate.Refined,
                        limit,
                        refined >= limit,
                        estimate.Refined >= limit
                    )
                );
            }

            outputs.Add(new RefineryOutputSection(Access(output.Key), output.Key, at, recipes));
        }

        return new RefinerySection(
            mine is null ? null : Mine(mine, left),
            [.. outputs.OrderBy(o => o.SquadId is null).ThenBy(o => o.SquadId)]
        );
    }

    /// <summary>The orders of the caller with source left now, or <c>null</c> when it has
    /// none.</summary>
    private RefineryMine? Mine(
        RefineryQueue row,
        IReadOnlyDictionary<(int? SquadId, int Recipe, RefineryQueue Row), int> left
    )
    {
        var version = RefineryVersions.Find(row.Version);
        List<RefineryOrderSection> orders =
        [
            .. Slots(row.Slots)
                .Where(s => s.Kind == "order" && s.Source > 0)
                .Select(s => (Slot: s, Now: left.GetValueOrDefault((s.SquadId, s.Recipe, row))))
                .Where(p => p.Now > 0)
                .Select(p =>
                {
                    var known = version?.Recipe(p.Slot.Recipe);
                    return new RefineryOrderSection(
                        p.Slot.Recipe,
                        known?.Source,
                        known is null ? null : catalog.DisplayName(known.Source),
                        known?.Refined,
                        known is null ? null : catalog.DisplayName(known.Refined),
                        p.Slot.Source!.Value,
                        p.Now,
                        known?.SourceLimit,
                        p.Slot.Seconds ?? 0,
                        row.LastSeenAt.AddSeconds(p.Slot.Seconds ?? 0)
                    );
                }),
        ];
        return orders.Count == 0
            ? null
            : new RefineryMine(Access(row.SquadId), row.SquadId, row.LastSeenAt, orders);
    }

    private void Publish(Upload upload, Audience found, EventReader reader, RefineryFull full)
    {
        var label = found.Label(reader, full.StructureId);
        var squadId = full.Slot.SquadId;
        var owner = squadId is null ? "personal" : $"squad {squadId}";
        publisher!.Publish(
            FullType,
            upload.ReceivedAt,
            new RefineryFullData(
                reader.Policy,
                new EventMessage(
                    $"{label}: {owner} output full: "
                        + $"{catalog.DisplayName(full.Recipe.Refined)} ({full.Slot.Refined})",
                    $"refinery:{full.StructureId}:{owner.Replace(' ', '-')}:{full.Recipe.Refined}",
                    EventMessage.AlertKind
                ),
                reader.Id,
                found.OriginId,
                full.StructureId.ToString(),
                label,
                found.War,
                Access(squadId),
                squadId,
                full.DiscordUserId?.ToString(),
                full.Recipe.Refined,
                full.Slot.Refined,
                full.Limit,
                full.ObservedAt
            )
        );
    }
}
