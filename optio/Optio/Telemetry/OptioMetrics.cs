using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Optio.Telemetry;

/// <summary>The metrics of Optio, on the meter <see cref="TelemetrySetup.Name"/>.</summary>
internal sealed class OptioMetrics
{
    public const string Events = "optio.events";
    public const string EventAge = "optio.events.age";
    public const string Streams = "optio.streams";
    public const string StreamUsers = "optio.stream.users";
    public const string EventsPublished = "optio.events.published";
    public const string Queries = "optio.queries";
    public const string ToolCalls = "optio.tool.calls";
    public const string ModelTokens = "optio.model.tokens";
    public const string ScheduleRuns = "optio.schedules.runs";
    public const string DiscordRequestDuration = "optio.discord.request.duration";
    public const string GatewayEvents = "optio.discord.gateway.events";
    public const string CacheLookups = "optio.cache.lookups";
    public const string GuildTag = "guild";
    public const string TypeTag = "type";
    public const string CauseTag = "cause";
    public const string ServiceTag = "service";
    public const string ToolTag = "tool";
    public const string OutcomeTag = "outcome";
    public const string SourceTag = "source";
    public const string KindTag = "kind";
    public const string RouteTag = "route";
    public const string CacheTag = "cache";
    public const string ResultTag = "result";
    public const string UserAgentNameTag = "user_agent.name";
    public const string UserAgentVersionTag = "user_agent.version";

    private readonly Counter<long> _events;
    private readonly Histogram<double> _eventAge;
    private readonly UpDownCounter<long> _streams;
    private readonly UpDownCounter<long> _streamUsers;
    private readonly Counter<long> _eventsPublished;
    private readonly Counter<long> _queries;
    private readonly Counter<long> _toolCalls;
    private readonly Counter<long> _modelTokens;
    private readonly Counter<long> _scheduleRuns;
    private readonly Histogram<double> _discordRequestDuration;
    private readonly Counter<long> _gatewayEvents;
    private readonly Counter<long> _cacheLookups;

    public OptioMetrics(IMeterFactory meterFactory)
    {
        Meter = meterFactory.Create(TelemetrySetup.Name, OptioVersion.Value);
        _events = Meter.CreateCounter<long>(
            Events,
            "{event}",
            "The events that the reader of each open stream got from the broker, by outcome: sent "
                + "(to the client), denied (the policy does not permit it), no_bot (the bot is not "
                + "in the guild), or invalid (not valid, or an unknown policy version)."
        );
        _eventAge = Meter.CreateHistogram<double>(
            EventAge,
            "s",
            "The age of each event when Optio sends it to a client. A high age in normal "
                + "operation shows that a client or Optio is slow."
        );
        _streams = Meter.CreateUpDownCounter<long>(
            Streams,
            "{stream}",
            "The open streams, by the name and the version of the client."
        );
        _streamUsers = Meter.CreateUpDownCounter<long>(
            StreamUsers,
            "{user}",
            "The users with one open stream or more, by guild."
        );
        _eventsPublished = Meter.CreateCounter<long>(
            EventsPublished,
            "{event}",
            "The events on the broker, by guild and source: one time for each event, not for each "
                + "stream. Each instance of Optio counts each event."
        );
        _queries = Meter.CreateCounter<long>(
            Queries,
            "{query}",
            "The queries that closed, by the cause of spec/06-query.md, for example answer, "
                + "failed, or interrupted, and by the name and the version of the client."
        );
        _toolCalls = Meter.CreateCounter<long>(
            ToolCalls,
            "{call}",
            "The tool calls of the queries, by service, tool, and outcome: ok, error (the tool "
                + "gave an error), or failed (no result from the service)."
        );
        _modelTokens = Meter.CreateCounter<long>(
            ModelTokens,
            "{token}",
            "The tokens of the requests to the model, by guild and type: input, output, "
                + "cache_read, or cache_write."
        );
        _scheduleRuns = Meter.CreateCounter<long>(
            ScheduleRuns,
            "{run}",
            "The runs of the schedules, by guild, kind (reminder or query), and outcome, for "
                + "example ok, partial, failed, refused, no_grant, result_unknown, or timeout."
        );
        _discordRequestDuration = Meter.CreateHistogram<double>(
            DiscordRequestDuration,
            "s",
            "The requests of the bot to the REST API of Discord, by outcome (ok, client_error, "
                + "rate_limited (429), server_error (5xx), or error (no answer)) and route."
        );
        _gatewayEvents = Meter.CreateCounter<long>(
            GatewayEvents,
            "{event}",
            "The gateway events that change the cache of the members and their roles, by type: "
                + "ready, guild_create, member_chunk, member_add, member_update, or member_remove."
        );
        _cacheLookups = Meter.CreateCounter<long>(
            CacheLookups,
            "{lookup}",
            "The lookups in a cache, by cache (member_connect, member_access, member, or "
                + "token_exchange) and result (hit or miss)."
        );
    }

    public Meter Meter { get; }

    /// <summary>Records a request to Discord. <paramref name="status"/> is <c>null</c> without an
    /// answer.</summary>
    public void DiscordRequest(TimeSpan duration, int? status, string route) =>
        _discordRequestDuration.Record(
            duration.TotalSeconds,
            new KeyValuePair<string, object?>(OutcomeTag, DiscordOutcome(status)),
            new KeyValuePair<string, object?>(RouteTag, route)
        );

    public void GatewayEvent(string type) =>
        _gatewayEvents.Add(1, new KeyValuePair<string, object?>(TypeTag, type));

    public void CacheLookup(string cache, bool hit) =>
        _cacheLookups.Add(
            1,
            new KeyValuePair<string, object?>(CacheTag, cache),
            new KeyValuePair<string, object?>(ResultTag, hit ? "hit" : "miss")
        );

    internal static string DiscordOutcome(int? status) =>
        status switch
        {
            null => "error",
            429 => "rate_limited",
            >= 500 => "server_error",
            >= 400 => "client_error",
            _ => "ok",
        };

    public void Event(string outcome) =>
        _events.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void EventAgeOf(string source, TimeSpan age) =>
        _eventAge.Record(age.TotalSeconds, new KeyValuePair<string, object?>(SourceTag, source));

    public void StreamOpened(ClientAgent? agent) => _streams.Add(1, Agent(agent));

    public void StreamClosed(ClientAgent? agent) => _streams.Add(-1, Agent(agent));

    /// <summary>A user of <paramref name="guild"/> opened a first stream (+1), or closed the last
    /// one (-1).</summary>
    public void StreamUser(ulong guild, int change) => _streamUsers.Add(change, Guild(guild));

    public void EventPublished(ulong guild, string source) =>
        _eventsPublished.Add(1, Guild(guild), new(SourceTag, source));

    public void ScheduleRun(ulong guild, string kind, string outcome) =>
        _scheduleRuns.Add(
            1,
            Guild(guild),
            new KeyValuePair<string, object?>(KindTag, kind),
            new KeyValuePair<string, object?>(OutcomeTag, outcome)
        );

    public void QueryClosed(string cause, ClientAgent? agent)
    {
        var tags = Agent(agent);
        tags.Add(new(CauseTag, cause));
        _queries.Add(1, in tags);
    }

    public void ToolCall(string service, string tool, string outcome) =>
        _toolCalls.Add(
            1,
            new KeyValuePair<string, object?>(ServiceTag, service),
            new KeyValuePair<string, object?>(ToolTag, tool),
            new KeyValuePair<string, object?>(OutcomeTag, outcome)
        );

    public void TokensUsed(ulong guild, Harness.ModelUsage usage)
    {
        var id = Guild(guild);
        _modelTokens.Add(usage.Input, id, new(TypeTag, "input"));
        _modelTokens.Add(usage.Output, id, new(TypeTag, "output"));
        _modelTokens.Add(usage.CacheRead, id, new(TypeTag, "cache_read"));
        _modelTokens.Add(usage.CacheWrite, id, new(TypeTag, "cache_write"));
    }

    /// <summary>The tags of the name and the version of the client, or no tag for a client with
    /// another header or a query with no client.</summary>
    private static TagList Agent(ClientAgent? agent) =>
        agent is null
            ? []
            : [new(UserAgentNameTag, agent.Name), new(UserAgentVersionTag, agent.Version)];

    /// <summary>The tag of a guild: its ID as a string. The number of guilds is small, so the
    /// number of series stays small.</summary>
    private static KeyValuePair<string, object?> Guild(ulong guild) =>
        new(GuildTag, guild.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
