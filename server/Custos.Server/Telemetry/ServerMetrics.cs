using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Custos.Server.Events;

namespace Custos.Server.Telemetry;

/// <summary>The instruments of the server, on the meter of <see cref="CustosTelemetry"/>.</summary>
internal sealed class ServerMetrics
{
    public const string Uploads = "custos.uploads";
    public const string UploadParseDuration = "custos.upload.parse.duration";
    public const string WarApiAnswers = "custos.war_api.answers";
    public const string DiscordRequestDuration = "custos.discord.request.duration";
    public const string McpToolCalls = "custos.mcp.tool.calls";
    public const string McpToolDuration = "custos.mcp.tool.duration";
    public const string Events = "custos.events";
    public const string UnknownVersions = "custos.pins.unknown_versions";
    public const string GatewayEvents = "custos.discord.gateway.events";
    public const string CacheLookups = "custos.cache.lookups";
    public const string ProductionCrates = "custos.production.crates";
    public const string ActiveBatches = "custos.production.batches.active";
    public const string TunnelSupplies = "custos.tunnel.supplies";
    public const string TechUnlocked = "custos.tech.unlocked";
    public const string StockpileItemCrates = "custos.stockpile.item_crates";
    public const string StockpileVehicles = "custos.stockpile.vehicles";
    public const string StockpileVehicleCrates = "custos.stockpile.vehicle_crates";
    public const string StockpileStructures = "custos.stockpile.structures";
    public const string StockpileStructureCrates = "custos.stockpile.structure_crates";
    public const string FieldNodes = "custos.field.nodes";
    public const string FieldRespawnInterval = "custos.field.respawn.interval";
    public const string Requests = "custos.requests";
    public const string RequestCrates = "custos.requests.crates";
    public const string RequestOpenAge = "custos.requests.open.age";
    public const string RequestFulfilmentDuration = "custos.requests.fulfilment.duration";
    public const string OutcomeTag = "outcome";
    public const string RouteTag = "route";
    public const string TypeTag = "type";
    public const string CacheTag = "cache";
    public const string ResultTag = "result";
    public const string GuildTag = "guild";
    public const string CategoryTag = "category";
    public const string StructureTag = "structure";
    public const string LabelTag = "label";
    public const string StructureTypeTag = "structure_type";
    public const string StockpileTag = "stockpile";
    public const string ItemTag = "item";
    public const string TechTag = "tech";
    public const string WarTag = "war";
    public const string StageTag = "stage";
    public const string StateTag = "state";
    public const string GoalTag = "goal";
    public const string RequestedCratesTag = "requested_crates";

    /// <summary>The gauges of the stockpiles: one for each category, except the loose
    /// items.</summary>
    private static readonly (string Category, string Name, string Unit, string What)[] Stockpiles =
    [
        ("item_crate", StockpileItemCrates, "{crate}", "The item crates"),
        ("vehicle", StockpileVehicles, "{vehicle}", "The vehicles"),
        ("vehicle_crate", StockpileVehicleCrates, "{crate}", "The vehicle crates"),
        ("structure", StockpileStructures, "{structure}", "The structures (shippables)"),
        ("structure_crate", StockpileStructureCrates, "{crate}", "The structure crates"),
    ];

    /// <summary>The bucket limits of the respawn interval of a field in seconds: 5 minutes to 6
    /// hours.</summary>
    /// <summary>The bucket limits of the fulfilment of a production request in seconds: 10
    /// minutes to 2 weeks.</summary>
    private static readonly double[] FulfilmentBuckets =
    [
        600,
        1800,
        3600,
        7200,
        14400,
        28800,
        43200,
        86400,
        172800,
        345600,
        604800,
        1209600,
    ];

    private static readonly double[] RespawnBuckets =
    [
        300,
        600,
        900,
        1800,
        2700,
        3600,
        5400,
        7200,
        10800,
        14400,
        21600,
    ];

    private readonly Counter<long> _uploads;
    private readonly Histogram<double> _uploadParseDuration;
    private readonly Counter<long> _warApiAnswers;
    private readonly Histogram<double> _discordRequestDuration;
    private readonly Counter<long> _mcpToolCalls;
    private readonly Histogram<double> _mcpToolDuration;
    private readonly Counter<long> _events;
    private readonly Counter<long> _unknownVersions;
    private readonly Counter<long> _gatewayEvents;
    private readonly Counter<long> _cacheLookups;
    private readonly Histogram<double> _fieldRespawnInterval;
    private readonly Histogram<double> _requestFulfilment;
    private IReadOnlyList<ProductionCrates> _productionCrates = [];
    private RequestMetrics _requests = RequestMetrics.Empty;
    private IReadOnlyList<ActiveBatches> _activeBatches = [];
    private PinState _pinState = PinState.Empty;

    public ServerMetrics(Meter meter)
    {
        _uploads = meter.CreateCounter<long>(
            Uploads,
            "{upload}",
            "The uploads that reached the handler, by outcome."
        );
        _uploadParseDuration = meter.CreateHistogram<double>(
            UploadParseDuration,
            "s",
            "The time to parse the map data file of an upload."
        );
        _warApiAnswers = meter.CreateCounter<long>(
            WarApiAnswers,
            "{answer}",
            "The requests for the current war to the war API, by outcome: fresh, stale (the "
                + "server used the last answer), or none."
        );
        _discordRequestDuration = meter.CreateHistogram<double>(
            DiscordRequestDuration,
            "s",
            "The requests of the bot to the REST API of Discord, by outcome (ok, client_error, "
                + "rate_limited (429), server_error (5xx), or error (no answer)) and route."
        );
        _mcpToolCalls = meter.CreateCounter<long>(
            McpToolCalls,
            "{call}",
            "The calls of MCP tools, by tool, outcome, and access of the caller."
        );
        _mcpToolDuration = meter.CreateHistogram<double>(
            McpToolDuration,
            "s",
            "The duration of the calls of MCP tools, by tool, outcome, and access of the caller."
        );
        _events = meter.CreateCounter<long>(
            Events,
            "{event}",
            "The events for the broker, by outcome: published, no_stream (no stream has the "
                + "subject), dropped (the queue was full), or failed (no acknowledgement)."
        );
        _unknownVersions = meter.CreateCounter<long>(
            UnknownVersions,
            "{pin}",
            "The pins whose values match no known version of their structure, by workflow."
        );
        _gatewayEvents = meter.CreateCounter<long>(
            GatewayEvents,
            "{event}",
            "The gateway events that change the cache of the guilds and their roles, by type."
        );
        _cacheLookups = meter.CreateCounter<long>(
            CacheLookups,
            "{lookup}",
            "The lookups in a cache of Discord data, by cache (guild or member_name) and result "
                + "(hit or miss)."
        );
        meter.CreateObservableGauge(
            ProductionCrates,
            () =>
                _productionCrates.SelectMany(c =>
                    new[]
                    {
                        (Stage: "started", Crates: c.Started),
                        (Stage: "finished", Crates: c.Finished),
                    }.Select(s => new Measurement<long>(
                        s.Crates,
                        new KeyValuePair<string, object?>(GuildTag, Guild(c.GuildId)),
                        new KeyValuePair<string, object?>(WarTag, c.War),
                        new KeyValuePair<string, object?>(CategoryTag, c.Category),
                        new KeyValuePair<string, object?>(ItemTag, c.Item ?? "unknown"),
                        new KeyValuePair<string, object?>(StageTag, s.Stage)
                    ))
                ),
            "{crate}",
            "The crates of the factory batches of the war up to now, by guild, war, category, "
                + "item, and stage: started (the first sighting) or finished (the estimate of the "
                + "end)."
        );
        meter.CreateObservableGauge(
            ActiveBatches,
            () =>
                _activeBatches.Select(a => new Measurement<int>(
                    a.Batches,
                    new KeyValuePair<string, object?>(GuildTag, Guild(a.GuildId)),
                    new KeyValuePair<string, object?>(CategoryTag, a.Category)
                )),
            "{batch}",
            "The factory batches that have started and not ended (by the estimate), by guild and "
                + "category."
        );
        meter.CreateObservableGauge(
            TunnelSupplies,
            () =>
                _pinState.Tunnels.Select(t => new Measurement<int>(t.Supplies, Tags(t.Structure))),
            "{supply}",
            "The Maintenance Supplies of each maintenance tunnel, by guild and structure."
        );
        meter.CreateObservableGauge(
            TechUnlocked,
            () =>
                _pinState.Tech.Select(t => new Measurement<int>(
                    t.Structures,
                    new KeyValuePair<string, object?>(GuildTag, Guild(t.GuildId)),
                    new KeyValuePair<string, object?>(StructureTypeTag, t.CodeName),
                    new KeyValuePair<string, object?>(TechTag, t.Tech)
                )),
            "{structure}",
            "The structures with a tech item unlocked, by guild, structure type, and tech item."
        );
        foreach (var (category, name, unit, what) in Stockpiles)
        {
            meter.CreateObservableGauge(
                name,
                () =>
                    _pinState
                        .Stockpiles.Where(s => s.Category == category)
                        .Select(s =>
                        {
                            var tags = Tags(s.Structure);
                            tags.Add(StockpileTag, s.Stockpile);
                            tags.Add(ItemTag, s.Item);
                            return new Measurement<int>(s.Quantity, tags);
                        }),
                unit,
                $"{what} of each stockpile, by guild, structure, stockpile, and item."
            );
        }
        meter.CreateObservableGauge(
            FieldNodes,
            () => _pinState.Fields.Select(f => new Measurement<int>(f.Nodes, Tags(f.Structure))),
            "{node}",
            "The resource nodes that remain in each resource field, by guild and structure."
        );
        meter.CreateObservableGauge(
            Requests,
            () =>
                _requests.Counts.Select(c =>
                {
                    var tags = Tags(c.Request);
                    tags.Add(WarTag, c.War);
                    tags.Add(StateTag, c.State);
                    return new Measurement<int>(c.Requests, tags);
                }),
            "{request}",
            "The production requests of the current war, by guild, war, category, item, state "
                + "(open, fulfilled, or cancelled), and goal (finite or indefinite)."
        );
        meter.CreateObservableGauge(
            RequestCrates,
            () =>
                _requests.Crates.SelectMany(c =>
                    new[]
                    {
                        (Stage: "requested", Crates: c.Requested),
                        (Stage: "done", Crates: c.Done),
                    }.Select(s =>
                    {
                        var tags = Tags(c.Request);
                        tags.Add(WarTag, c.War);
                        tags.Add(StageTag, s.Stage);
                        return new Measurement<long>(s.Crates, tags);
                    })
                ),
            "{crate}",
            "The crates of the production requests of the current war, by guild, war, category, "
                + "item, goal, and stage: requested (the goals of the requests that are not "
                + "cancelled; an open indefinite request has none) or done (the full queues that "
                + "counted)."
        );
        meter.CreateObservableGauge(
            RequestOpenAge,
            () =>
                _requests.Open.Select(o =>
                {
                    var tags = Tags(o.Request);
                    tags.Add(RequestedCratesTag, o.RequestedCrates);
                    return new Measurement<double>(o.Age.TotalSeconds, tags);
                }),
            "s",
            "The time since the creation of each open production request, by guild, category, "
                + "item, goal, and requested_crates (the crates of the goal, or none)."
        );
        _requestFulfilment = meter.CreateHistogram(
            RequestFulfilmentDuration,
            "s",
            "The time from the creation to the fulfilment of a production request, by guild, "
                + "category, item, and goal.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = FulfilmentBuckets }
        );
        _fieldRespawnInterval = meter.CreateHistogram(
            FieldRespawnInterval,
            "s",
            "The estimated interval from the depletion to the spawn of a resource field, by guild "
                + "and structure type.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = RespawnBuckets }
        );
    }

    /// <summary>The tags of a structure: the guild, the ID, the label, and the type.</summary>
    private static TagList Tags(PinStructure structure) =>
        new()
        {
            { GuildTag, Guild(structure.GuildId) },
            { StructureTag, structure.StructureId.ToString() },
            { LabelTag, structure.Label },
            { StructureTypeTag, structure.CodeName },
        };

    /// <summary>Replaces the snapshots that the gauges of the factory batches read.</summary>
    public void SetProduction(
        IReadOnlyList<ProductionCrates> crates,
        IReadOnlyList<ActiveBatches> batches
    )
    {
        _productionCrates = crates;
        _activeBatches = batches;
    }

    /// <summary>Replaces the snapshot that the gauges of the production requests read.</summary>
    public void SetRequests(RequestMetrics state) => _requests = state;

    /// <summary>Records the time from the creation to the fulfilment of a request.</summary>
    public void RequestFulfilled(RequestTags request, TimeSpan duration) =>
        _requestFulfilment.Record(duration.TotalSeconds, Tags(request));

    /// <summary>The tags of a request: the guild, the category, the item, and the goal.</summary>
    private static TagList Tags(RequestTags request) =>
        new()
        {
            { GuildTag, Guild(request.GuildId) },
            { CategoryTag, request.Category },
            { ItemTag, request.Item },
            { GoalTag, request.Indefinite ? "indefinite" : "finite" },
        };

    /// <summary>Replaces the snapshot that the gauges of the pin workflows read.</summary>
    public void SetPinState(PinState state) => _pinState = state;

    /// <summary>Records the estimated respawn interval of a field.</summary>
    public void FieldRespawn(long guildId, string codeName, TimeSpan interval) =>
        _fieldRespawnInterval.Record(
            interval.TotalSeconds,
            new KeyValuePair<string, object?>(GuildTag, Guild(guildId)),
            new KeyValuePair<string, object?>(StructureTypeTag, codeName)
        );

    private static string Guild(long guildId) => guildId.ToString(CultureInfo.InvariantCulture);

    public void GatewayEvent(string type) =>
        _gatewayEvents.Add(1, new KeyValuePair<string, object?>(TypeTag, type));

    public void CacheLookup(string cache, bool hit) =>
        _cacheLookups.Add(
            1,
            new KeyValuePair<string, object?>(CacheTag, cache),
            new KeyValuePair<string, object?>(ResultTag, hit ? "hit" : "miss")
        );

    public void UnknownVersion(string workflow) =>
        _unknownVersions.Add(1, new KeyValuePair<string, object?>("workflow", workflow));

    public void Event(EventOutcome outcome) =>
        _events.Add(
            1,
            Outcome(
                outcome switch
                {
                    EventOutcome.NoStream => "no_stream",
                    _ => outcome.ToString().ToLowerInvariant(),
                }
            )
        );

    /// <summary>
    /// Counts an upload that reached the handler. The outcome comes from the HTTP status of the
    /// answer. A refusal before the handler (401, 415, 429) is only in the metrics of ASP.NET Core.
    /// </summary>
    public void Upload(int status) => _uploads.Add(1, Outcome(UploadOutcome(status)));

    public void UploadParsed(TimeSpan duration) =>
        _uploadParseDuration.Record(duration.TotalSeconds);

    public void WarApiAnswer(WarApiOutcome outcome) =>
        _warApiAnswers.Add(1, Outcome(outcome.ToString().ToLowerInvariant()));

    /// <summary>Records a request to Discord. <paramref name="status"/> is <c>null</c> without an
    /// answer.</summary>
    public void DiscordRequest(TimeSpan duration, int? status, string route) =>
        _discordRequestDuration.Record(
            duration.TotalSeconds,
            Outcome(DiscordOutcome(status)),
            new KeyValuePair<string, object?>(RouteTag, route)
        );

    public void McpToolCall(string tool, string outcome, string access, TimeSpan duration)
    {
        var tags = new TagList
        {
            { "tool", tool },
            { OutcomeTag, outcome },
            { "access", access },
        };
        _mcpToolCalls.Add(1, tags);
        _mcpToolDuration.Record(duration.TotalSeconds, tags);
    }

    internal static string DiscordOutcome(int? status) =>
        status switch
        {
            null => "error",
            429 => "rate_limited",
            >= 500 => "server_error",
            >= 400 => "client_error",
            _ => "ok",
        };

    internal static string UploadOutcome(int status) =>
        status switch
        {
            StatusCodes.Status200OK => "accepted",
            StatusCodes.Status403Forbidden => "forbidden",
            StatusCodes.Status413PayloadTooLarge => "too_large",
            StatusCodes.Status415UnsupportedMediaType => "unsupported_media_type",
            StatusCodes.Status422UnprocessableEntity => "not_map_data",
            StatusCodes.Status503ServiceUnavailable => "unavailable",
            _ => "error",
        };

    private static KeyValuePair<string, object?> Outcome(string value) => new(OutcomeTag, value);
}

/// <summary>The crates of the factory batches of a guild in a war up to now, by category and
/// item: <see cref="Started"/> by the first sighting, <see cref="Finished"/> by the estimate of
/// the end. <see cref="Item"/> is <c>null</c> when the factory version does not know the
/// item.</summary>
internal sealed record ProductionCrates(
    long GuildId,
    int War,
    string Category,
    string? Item,
    long Started,
    long Finished
);

/// <summary>The tags of a production request.</summary>
internal sealed record RequestTags(long GuildId, string Category, string Item, bool Indefinite);

/// <summary>The count of the requests of one kind in a state.</summary>
internal sealed record RequestCount(RequestTags Request, int War, string State, int Requests);

/// <summary>The requested and the done crates of the requests of one kind.</summary>
internal sealed record RequestCrateTotals(RequestTags Request, int War, long Requested, long Done);

/// <summary>An open request, with the crates of its goal (or <c>none</c>) as text.</summary>
internal sealed record OpenRequest(RequestTags Request, string RequestedCrates, TimeSpan Age);

/// <summary>The snapshot of the gauges of the production requests.</summary>
internal sealed record RequestMetrics(
    IReadOnlyList<RequestCount> Counts,
    IReadOnlyList<RequestCrateTotals> Crates,
    IReadOnlyList<OpenRequest> Open
)
{
    public static readonly RequestMetrics Empty = new([], [], []);
}

/// <summary>The count of active factory batches of a guild in a category.</summary>
internal sealed record ActiveBatches(long GuildId, string Category, int Batches);

/// <summary>A structure in the tags of a gauge. <see cref="Label"/> is the label that
/// shows.</summary>
internal sealed record PinStructure(long GuildId, Guid StructureId, string Label, string CodeName);

/// <summary>The Maintenance Supplies of a maintenance tunnel.</summary>
internal sealed record TunnelSupplies(PinStructure Structure, int Supplies);

/// <summary>The count of structures of a guild and type with a tech item unlocked.</summary>
internal sealed record TechUnlocks(long GuildId, string CodeName, string Tech, int Structures);

/// <summary>The quantity of an entry of a stockpile that is not a loose item. <see
/// cref="Stockpile"/> is the name, or <c>public</c>.</summary>
internal sealed record StockpileQuantity(
    PinStructure Structure,
    string Stockpile,
    string Category,
    string Item,
    int Quantity
);

/// <summary>The resource nodes that remain in a resource field.</summary>
internal sealed record FieldNodes(PinStructure Structure, int Nodes);

/// <summary>The current state of the pin workflows in the current war, for the gauges.</summary>
internal sealed record PinState(
    IReadOnlyList<TunnelSupplies> Tunnels,
    IReadOnlyList<TechUnlocks> Tech,
    IReadOnlyList<StockpileQuantity> Stockpiles,
    IReadOnlyList<FieldNodes> Fields
)
{
    public static readonly PinState Empty = new([], [], [], []);
}

internal enum WarApiOutcome
{
    Fresh,
    Stale,
    None,
}
