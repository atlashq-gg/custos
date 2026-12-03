using System.Text.Json;
using System.Text.Json.Nodes;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Events;
using Custos.Server.MapData;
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
internal sealed record RefinerySection(IReadOnlyList<RefineryQueueSection> Queues);

internal sealed record RefineryQueueSection(
    string? UserId,
    string? UserName,
    string Access,
    int? SquadId,
    string? Version,
    DateTimeOffset ObservedAt,
    IReadOnlyList<RefinerySlotSection> Slots,
    IReadOnlyList<RefinerySubmitted> Submitted
);

/// <summary>The source material that a player put in a refinery during the war, at
/// least.</summary>
internal sealed record RefinerySubmitted(
    string? SourceCodeName,
    string? SourceName,
    int Amount,
    int Estimated
);

internal sealed record RefinerySlotSection(
    string Kind,
    string Access,
    int Recipe,
    string? SourceCodeName,
    string? SourceName,
    int? SourceLeft,
    int? SourceLimit,
    string? RefinedCodeName,
    string? RefinedName,
    int Refined,
    int? Limit,
    bool Full,
    int? SecondsLeft,
    DateTimeOffset? EstimatedFinishAt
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
    MemberNames? names = null,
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
            "queues gives the queue of each player (user_id, user_name) that uploaded the "
                + "refinery: of a squad (access squad, squad_id) or personal. An order slot has "
                + "source_left (the source material of the player that is left), source_limit "
                + "(the most that one player can put in), and seconds_left. refined is the "
                + "refined material that is ready to collect: for a squad, the shared output of "
                + "the squad. limit is the most that the slot holds. A full slot stops the queue "
                + "until a player collects the output. estimated_finish_at is observed_at plus "
                + "seconds_left. submitted gives the source material that the player put in this "
                + "refinery during the war: amount at least, and estimated when the queue ran "
                + "without a stop. version is the refinery version.",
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

        var submitted = (
            await db
                .RefinerySubmissions.AsNoTracking()
                .Where(r =>
                    r.WarId == warId && guilds.Contains(r.GuildId) && ids.Contains(r.StructureId)
                )
                .GroupBy(r => new
                {
                    r.GuildId,
                    r.StructureId,
                    r.UserId,
                    r.SourceCodeName,
                })
                .Select(g => new
                {
                    g.Key,
                    Amount = g.Sum(r => r.Submitted),
                    Estimated = g.Sum(r => r.Estimated),
                })
                .ToListAsync(cancellationToken)
        ).ToLookup(
            s => (s.Key.GuildId, s.Key.StructureId, s.Key.UserId),
            s => new RefinerySubmitted(
                s.Key.SourceCodeName,
                s.Key.SourceCodeName is null ? null : catalog.DisplayName(s.Key.SourceCodeName),
                s.Amount,
                s.Estimated
            )
        );

        Dictionary<(long, long), string?> userNames = [];
        foreach (var guild in names is null ? [] : rows.GroupBy(r => r.GuildId))
        {
            var found = await names!.GetAsync(
                (ulong)guild.Key,
                guild.Where(r => r.DiscordUserId is not null).Select(r => (ulong)r.DiscordUserId!),
                cancellationToken
            );
            foreach (var (user, name) in found)
                userNames[(guild.Key, (long)user)] = name;
        }

        return rows.GroupBy(r => r.StructureId)
            .ToDictionary(
                g => g.Key,
                object (g) =>
                    new RefinerySection([
                        .. g.OrderBy(r => r.SquadId is null)
                            .ThenBy(r => r.SquadId)
                            .ThenByDescending(r => r.ObservedAt)
                            .Select(r =>
                                ToSection(
                                    r,
                                    r.DiscordUserId is { } user
                                        ? userNames.GetValueOrDefault((r.GuildId, user))
                                        : null,
                                    [.. submitted[(r.GuildId, r.StructureId, r.UserId)]]
                                )
                            ),
                    ])
            );
    }

    /// <summary>The most that a slot holds, or <c>null</c> for a recipe that the version does
    /// not know.</summary>
    internal static int? Limit(RefineryVersion? version, int recipe, bool squad) =>
        version?.Recipe(recipe)?.Limit * (squad ? RefineryVersion.SquadFactor : 1);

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
            earlier.Refined >= Limit(version, earlier.Recipe, earlier.SquadId is not null)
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
                && Limit(version, slot.Recipe, slot.SquadId is not null) is { } limit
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

    /// <summary>The slots in the version of the row, never in the newest version.</summary>
    private RefineryQueueSection ToSection(
        RefineryQueue row,
        string? userName,
        IReadOnlyList<RefinerySubmitted> submitted
    )
    {
        var version = RefineryVersions.Find(row.Version);
        return new RefineryQueueSection(
            row.DiscordUserId?.ToString(),
            userName,
            Access(row.SquadId),
            row.SquadId,
            row.Version,
            row.ObservedAt,
            [
                .. Slots(row.Slots)
                    .Select(slot =>
                    {
                        var recipe = version?.Recipe(slot.Recipe);
                        var limit = Limit(version, slot.Recipe, slot.SquadId is not null);
                        return new RefinerySlotSection(
                            slot.Kind,
                            Access(slot.SquadId),
                            slot.Recipe,
                            recipe?.Source,
                            recipe is null ? null : catalog.DisplayName(recipe.Source),
                            slot.Source,
                            slot.Kind == "order" ? recipe?.SourceLimit : null,
                            recipe?.Refined,
                            recipe is null ? null : catalog.DisplayName(recipe.Refined),
                            slot.Refined,
                            limit,
                            slot.Refined >= limit,
                            slot.Seconds,
                            slot.Seconds is > 0
                                ? row.ObservedAt.AddSeconds(slot.Seconds.Value)
                                : null
                        );
                    }),
            ],
            submitted
        );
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
