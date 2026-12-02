using System.Globalization;
using System.Text.Json;
using Optio.Discord;
using Optio.Grants;
using Optio.Schedules;
using Optio.Storage;

namespace Optio.Harness;

/// <summary>
/// The schedule tools of Optio (#141). A user makes, lists, and cancels the own schedules in the
/// guild of the query: reminders and scheduled queries. The arguments of each target are fixed
/// when the user makes the schedule. Optio examines the permissions of each target then, and
/// again at each run.
/// </summary>
internal static class ScheduleTools
{
    /// <summary>The most targets of one schedule.</summary>
    public const int MaxTargets = 5;

    /// <summary>The most approved tools of one scheduled query.</summary>
    public const int MaxApprovedTools = 10;

    public const string IdArgument = "schedule_id";

    /// <summary>The internal write tools that a user can approve for a scheduled query. Each
    /// write tool of an MCP service is also approvable. <c>optio_schedule_create</c> is never
    /// approvable: a scheduled run cannot make a schedule.</summary>
    internal static readonly string[] ApprovableInternal =
    [
        DiscordTools.DirectMe.ModelName,
        "optio_discord_send_message",
        "optio_stream_notify",
        "optio_schedule_cancel",
    ];

    private static readonly IReadOnlyDictionary<string, ScheduleKind> Kinds = new Dictionary<
        string,
        ScheduleKind
    >
    {
        ["reminder"] = ScheduleKind.Reminder,
        ["query"] = ScheduleKind.Query,
    };

    private static readonly string[] LocalFormats = ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"];

    private static readonly IReadOnlyDictionary<string, ScheduleRepeat> Repeats = new Dictionary<
        string,
        ScheduleRepeat
    >
    {
        ["none"] = ScheduleRepeat.None,
        ["daily"] = ScheduleRepeat.Daily,
        ["weekly"] = ScheduleRepeat.Weekly,
        ["hours"] = ScheduleRepeat.Hours,
    };

    private static ToolOutput Error(string text) => new(text, IsError: true);

    /// <summary>The zone of the query request, else UTC. The zone of the request is only a
    /// default: a zone that is not known gives UTC.</summary>
    private static string UserZone(ToolUser user) =>
        user.TimeZone is { } zone && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _)
            ? zone
            : "UTC";

    /// <summary>Runs <paramref name="work"/> with the store of a new scope: the tools are
    /// singletons, and the store is scoped.</summary>
    private static async Task<T> WithStoreAsync<T>(
        IServiceScopeFactory scopes,
        Func<ScheduleStore, Task<T>> work
    )
    {
        await using var scope = scopes.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ScheduleStore>());
    }

    /// <summary>The name of a kind: <c>reminder</c> or <c>query</c>.</summary>
    internal static string KindName(ScheduleKind kind) => Kinds.First(k => k.Value == kind).Key;

    /// <summary>The repeat as a text for the user, for example <c>each 6 hours</c>.</summary>
    internal static string RepeatText(ScheduleRepeat repeat, int? hours) =>
        repeat switch
        {
            ScheduleRepeat.Daily => "daily",
            ScheduleRepeat.Weekly => "weekly",
            ScheduleRepeat.Hours => string.Create(
                CultureInfo.InvariantCulture,
                $"each {hours} hours"
            ),
            _ => "once",
        };

    /// <summary>The names of the targets of a run of a schedule
    /// (<see cref="ScheduleTarget.OfRun"/>).</summary>
    private static async Task<List<string>> TargetNamesAsync(
        MessageTargets targets,
        ToolUser user,
        ScheduleKind kind,
        IReadOnlyList<ScheduleTarget> list,
        CancellationToken cancellationToken
    )
    {
        List<string> names = [];
        foreach (var target in ScheduleTarget.OfRun(kind, list))
            names.Add(
                await targets.DescribeAsync(user.Guild, user.User, target, cancellationToken)
            );
        return names;
    }

    /// <summary>A schedule as the model gets it.</summary>
    private static async Task<object> ViewAsync(
        MessageTargets targets,
        ToolUser user,
        ScheduleRow row,
        CancellationToken cancellationToken
    )
    {
        var local = TimeZoneInfo.ConvertTime(
            row.NextRun,
            TimeZoneInfo.FindSystemTimeZoneById(row.TimeZone)
        );
        return new
        {
            schedule_id = row.Id,
            kind = KindName(row.Kind),
            text = row.Text,
            next_run = row.NextRun.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            next_run_local = local.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            local_weekday = local.DayOfWeek.ToString(),
            time_zone = row.TimeZone,
            repeat = RepeatText(row.Repeat, row.RepeatHours),
            targets = await TargetNamesAsync(
                targets,
                user,
                row.Kind,
                row.TargetList(),
                cancellationToken
            ),
            approved_tools = row.ApprovedTools,
        };
    }

    /// <summary>
    /// The tool <c>optio_schedule_create</c>. A scheduled query needs the grant of the user, and
    /// each approved tool must be a write tool in the tool list of the user now.
    /// <paramref name="tools"/> gives the tools of a query: the source holds this tool too, so
    /// the tool gets it only at a call.
    /// </summary>
    internal sealed class Create(
        IServiceScopeFactory scopes,
        MessageTargets targets,
        IDiscordMessenger discord,
        IMemberTimeouts timeouts,
        Func<IToolSource> tools
    ) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "schedule_create",
                "Schedule a request",
                "Creates a schedule. A reminder (kind reminder, the default): Optio sends the "
                    + "text. A scheduled query (kind query): Optio asks the text as a question "
                    + "for the user, and sends no answer. Only the message tools of its run send "
                    + "messages, so the question tells what to send, where, and when. Its run has "
                    + "the read tools, optio_discord_dm_me, and with no question only the write "
                    + "tools in approved_tools: write tools of a service, "
                    + "optio_discord_send_message, optio_stream_notify, and optio_schedule_cancel. "
                    + "A scheduled query has no targets, and needs the grant of the user, from "
                    + "/optio grant in Discord. A schedule runs one time, or again each day, each "
                    + "week, or each N hours. first_run is the local date and time in time_zone. "
                    + "Without time_zone, the zone is the zone of the user, else UTC. A reminder "
                    + "with no target is a direct message to the user. A channel target needs a "
                    + "channel from discord_list_channels and roles from discord_list_roles. A "
                    + "stream target goes to the user, to a member from discord_find_member, or to "
                    + "each member with everyone true. Optio examines the permissions now and at "
                    + "each run.",
                ToolJson.Schema(
                    $$"""
                    {
                      "type": "object",
                      "properties": {
                        "kind": {
                          "type": "string",
                          "enum": ["reminder", "query"],
                          "description": "reminder: the default. query: a scheduled query."
                        },
                        "text": {
                          "type": "string",
                          "description": "{{ScheduleStore.MaxText}} characters at most."
                        },
                        "approved_tools": {
                          "type": "array",
                          "items": { "type": "string" },
                          "description": "Only a query: tool names, {{MaxApprovedTools}} at most."
                        },
                        "first_run": {
                          "type": "string",
                          "description": "The local date and time, yyyy-MM-ddTHH:mm, no offset."
                        },
                        "time_zone": {
                          "type": "string",
                          "description": "An IANA time zone, for example Europe/Oslo."
                        },
                        "repeat": {
                          "type": "string",
                          "enum": ["none", "daily", "weekly", "hours"],
                          "description": "none: one run. hours: each repeat_hours hours."
                        },
                        "repeat_hours": { "type": "integer" },
                        "targets": {
                          "type": "array",
                          "description": "Only a reminder: {{MaxTargets}} at most. None: a DM.",
                          "items": {
                            "type": "object",
                            "properties": {
                              "kind": { "type": "string", "enum": ["direct", "channel", "stream"] },
                              "channel_id": { "type": "string" },
                              "role_ids": {
                                "type": "array",
                                "items": { "type": "string" },
                                "description": "The roles to mention in the channel."
                              },
                              "silent": {
                                "type": "boolean",
                                "description": "True: the mentions send no notification."
                              },
                              "user_id": {
                                "type": "string",
                                "description": "The member of a stream target. None: the user."
                              },
                              "everyone": {
                                "type": "boolean",
                                "description": "True: the stream of each member of the guild."
                              }
                            },
                            "required": ["kind"]
                          }
                        }
                      },
                      "required": ["text", "first_run"]
                    }
                    """
                ),
                ReadOnly: false
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            var (schedule, refusal) = Parse(user, arguments);
            if (schedule is null)
                return Error(refusal!);
            var (member, error) = await targets.MemberAsync(
                user.Guild,
                user.User,
                cancellationToken
            );
            if (member is null)
                return Error(error!);
            if (
                await timeouts.RefusalAsync(
                    user.Guild,
                    user.User,
                    member.Member.TimeOutUntil,
                    cancellationToken
                ) is
                { } timeout
            )
            {
                return Error(timeout);
            }
            foreach (var target in schedule.Targets!)
            {
                if (await targets.CheckTargetAsync(member, target, cancellationToken) is { } cause)
                    return Error(cause);
            }
            if (schedule.Kind == ScheduleKind.Query)
            {
                var (_, notApproved) = await ApprovedAsync(
                    user,
                    schedule.ApprovedTools!,
                    cancellationToken
                );
                if ((notApproved ?? await GrantRefusalAsync(user, cancellationToken)) is { } stop)
                    return Error(stop);
            }
            var (row, denied) = await WithStoreAsync(scopes, store =>
                store.CreateAsync(schedule, cancellationToken)
            );
            return row is null
                ? Error(denied!)
                : new(ToolJson.Serialize(await ViewAsync(targets, user, row, cancellationToken)));
        }

        /// <summary>The text, the first run in the zone of the user who asks, the repeat, and the
        /// name of each target. A scheduled query starts with <c>Scheduled query</c> and ends
        /// with each approved tool. Null for arguments that the call refuses.</summary>
        public async Task<IReadOnlyList<string?>?> ShownAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            if (Parse(user, arguments).Schedule is not { } schedule)
                return null;
            var local = TimeZoneInfo.ConvertTime(
                schedule.FirstRun,
                TimeZoneInfo.FindSystemTimeZoneById(UserZone(user))
            );
            List<string?> shown =
            [
                schedule.Text,
                local.ToString("ddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                RepeatText(schedule.Repeat, schedule.RepeatHours),
                .. await TargetNamesAsync(
                    targets,
                    user,
                    schedule.Kind,
                    schedule.Targets!,
                    cancellationToken
                ),
            ];
            if (schedule.Kind == ScheduleKind.Reminder)
                return shown;
            // A tool that the call refuses shows its name.
            var approved = schedule.ApprovedTools!;
            var (statuses, _) = await ApprovedAsync(user, approved, cancellationToken);
            return ["Scheduled query", .. shown, .. statuses ?? approved];
        }

        /// <summary>The status text of each approved tool, or the cause of a refusal. Each tool
        /// must be a write tool in the tool list of the user now, and an internal tool must be
        /// in <see cref="ApprovableInternal"/>.</summary>
        private async Task<(List<string>? Statuses, string? Error)> ApprovedAsync(
            ToolUser user,
            IReadOnlyList<string> names,
            CancellationToken cancellationToken
        )
        {
            if (names.Count == 0)
                return ([], null);
            await using var session = await tools().OpenAsync(user, cancellationToken);
            List<string> statuses = [];
            foreach (var name in names)
            {
                var tool = session.Tools.FirstOrDefault(t => t.Name == name);
                if (
                    tool is not { Write: true }
                    || (
                        name.StartsWith($"{InternalToolSource.Service}_", StringComparison.Ordinal)
                        && !ApprovableInternal.Contains(name)
                    )
                )
                {
                    return (
                        null,
                        $"A scheduled query cannot use the tool {name}. Approve only write tools "
                            + "of the tool list, and never optio_schedule_create."
                    );
                }
                statuses.Add(tool.Status);
            }
            return (statuses, null);
        }

        /// <summary>Null when the user has a grant. Else Optio sends the link of the grant in a
        /// direct message, and gives the cause of the refusal.</summary>
        private async Task<string?> GrantRefusalAsync(
            ToolUser user,
            CancellationToken cancellationToken
        )
        {
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<GrantFlow>() is not { } grants)
                return "Scheduled queries are not available in this deployment of Optio.";
            if (await grants.GetAsync(user.User, cancellationToken) is not null)
                return null;
            try
            {
                await discord.DirectAsync(
                    user.User,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"A scheduled query needs your grant. This link works for "
                            + $"{GrantFlow.LinkLifetime.TotalMinutes} minutes: "
                    ) + grants.Link(user.User),
                    cancellationToken
                );
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return "The user has no grant for scheduled queries. The user must send /optio "
                    + "grant in Discord, give the grant, and then ask again.";
            }
            return "The user has no grant for scheduled queries. Optio sent the link of the grant "
                + "to the user in a direct message. The user must give the grant, and then ask "
                + "again.";
        }

        /// <summary>The schedule of the arguments, or the cause of a refusal. The store examines
        /// the time, the repeat, and the limits.</summary>
        internal static (NewSchedule? Schedule, string? Error) Parse(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments
        )
        {
            var kind = ScheduleKind.Reminder;
            if (
                ToolJson.Text(arguments, "kind") is { } named
                && !Kinds.TryGetValue(named, out kind)
            )
                return (null, "The kind of a schedule is reminder or query.");
            if (DiscordTools.MessageText(arguments) is not { } text)
            {
                return (
                    null,
                    kind == ScheduleKind.Reminder
                        ? $"The text of a reminder has 1 to {ScheduleStore.MaxText} characters."
                        : $"The question has 1 to {ScheduleStore.MaxText} characters."
                );
            }
            var (approved, notApproved) = Approved(kind, arguments);
            if (approved is null)
                return (null, notApproved);

            string zone;
            if (ToolJson.Text(arguments, CurrentTime.ZoneArgument) is { } asked)
            {
                if (!TimeZoneInfo.TryFindSystemTimeZoneById(asked, out _))
                {
                    return (
                        null,
                        $"The time zone {asked} is not known. Use an IANA name, for example "
                            + "Europe/Oslo."
                    );
                }
                zone = asked;
            }
            else
            {
                zone = UserZone(user);
            }

            if (
                !DateTime.TryParseExact(
                    ToolJson.Text(arguments, "first_run"),
                    LocalFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var local
                )
            )
            {
                return (
                    null,
                    "Give first_run as the local date and time, yyyy-MM-ddTHH:mm, with no offset."
                );
            }
            var firstRun = ScheduleRule.Resolve(TimeZoneInfo.FindSystemTimeZoneById(zone), local);

            var repeat = ScheduleRepeat.None;
            if (
                ToolJson.Text(arguments, "repeat") is { } name
                && !Repeats.TryGetValue(name, out repeat)
            )
                return (null, "The repeat is none, daily, weekly, or hours.");
            int? hours =
                arguments.TryGetValue("repeat_hours", out var h)
                && h.ValueKind == JsonValueKind.Number
                && h.TryGetInt32(out var value)
                    ? value
                    : null;

            var (list, error) = Targets(kind, user, arguments);
            if (list is null)
                return (null, error);
            return (
                new NewSchedule(
                    user.Guild,
                    user.User,
                    kind,
                    text,
                    firstRun,
                    repeat,
                    repeat == ScheduleRepeat.Hours ? hours : null,
                    zone,
                    list,
                    approved
                ),
                null
            );
        }

        /// <summary>The approved tools of the arguments with no duplicate, or the cause of a
        /// refusal. Only a scheduled query has approved tools.</summary>
        private static (List<string>? Tools, string? Error) Approved(
            ScheduleKind kind,
            IReadOnlyDictionary<string, JsonElement> arguments
        )
        {
            if (!arguments.TryGetValue("approved_tools", out var value))
                return ([], null);
            if (kind != ScheduleKind.Query)
                return (null, "Only a scheduled query has approved tools.");
            if (
                value.ValueKind != JsonValueKind.Array
                || value.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.String)
            )
                return (null, "The approved tools are an array of tool names.");
            List<string> tools = [.. value.EnumerateArray().Select(t => t.GetString()!).Distinct()];
            return tools.Count > MaxApprovedTools
                ? (null, $"A scheduled query has {MaxApprovedTools} approved tools at most.")
                : (tools, null);
        }

        /// <summary>The targets of the arguments with no duplicate, or the cause of a refusal.
        /// Only a reminder has targets: a scheduled query sends no answer (#212).</summary>
        private static (List<ScheduleTarget>? Targets, string? Error) Targets(
            ScheduleKind kind,
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments
        )
        {
            if (!arguments.TryGetValue("targets", out var value))
                return ([], null);
            if (kind == ScheduleKind.Query)
            {
                return (
                    null,
                    "A scheduled query has no targets: Optio sends no answer. Approve a message "
                        + "tool, for example optio_discord_send_message, to send a message."
                );
            }
            if (value.ValueKind != JsonValueKind.Array)
                return (null, "The targets are an array.");
            List<ScheduleTarget> list = [];
            HashSet<string> keys = [];
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return (null, "Each target is an object with a kind.");
                var target = Target(
                    user,
                    item.EnumerateObject().ToDictionary(p => p.Name, p => p.Value)
                );
                if (target.Target is not { } parsed)
                    return (null, target.Error);
                var key = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{parsed.Kind}:{parsed.ChannelId}:{string.Join(',', parsed.RoleIds ?? [])}:"
                        + $"{parsed.Silent}:{parsed.UserId ?? user.User}"
                );
                if (keys.Add(key))
                    list.Add(parsed);
            }
            return list.Count > MaxTargets
                ? (null, $"A schedule has {MaxTargets} targets at most.")
                : (list, null);
        }

        private static (ScheduleTarget? Target, string? Error) Target(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> item
        )
        {
            switch (ToolJson.Text(item, "kind"))
            {
                case "direct":
                    return (new(ScheduleTargetKind.Direct), null);
                case "channel":
                    if (
                        DiscordTools.ParseId(item, DiscordTools.ChannelArgument) is not { } channel
                        || DiscordTools.Roles(item) is not { } roles
                    )
                    {
                        return (
                            null,
                            "A channel target needs the channel ID and the role IDs as text."
                        );
                    }
                    return (
                        new(
                            ScheduleTargetKind.Channel,
                            ChannelId: channel,
                            RoleIds: [.. roles.Order()],
                            Silent: DiscordTools.Flag(item, DiscordTools.SilentArgument)
                        ),
                        null
                    );
                case "stream":
                    if (DiscordTools.Flag(item, StreamNotify.EveryoneArgument))
                        return (new(ScheduleTargetKind.StreamGuild), null);
                    if (!item.ContainsKey(StreamNotify.UserArgument))
                        return (new(ScheduleTargetKind.StreamUser, UserId: user.User), null);
                    return DiscordTools.ParseId(item, StreamNotify.UserArgument) is { } member
                        ? (new(ScheduleTargetKind.StreamUser, UserId: member), null)
                        : (null, "Give the user ID of a stream target as text.");
                default:
                    return (null, "The kind of a target is direct, channel, or stream.");
            }
        }
    }

    internal sealed class List(IServiceScopeFactory scopes, MessageTargets targets) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "schedule_list",
                "List schedules",
                "Lists the active reminders and scheduled queries that the user made with "
                    + "schedule_create in this guild, by the next run, with their IDs, kinds, "
                    + "texts, repeats, targets, and approved tools. It holds no plans, runs, or "
                    + "events of the guild.",
                ToolJson.Schema("""{"type":"object","properties":{}}"""),
                ReadOnly: true
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            var rows = await WithStoreAsync(scopes, store =>
                store.ListAsync(user.Guild, user.User, cancellationToken)
            );
            List<object> views = [];
            foreach (var row in rows)
                views.Add(await ViewAsync(targets, user, row, cancellationToken));
            return new(ToolJson.Serialize(views));
        }
    }

    internal sealed class Cancel(IServiceScopeFactory scopes) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "schedule_cancel",
                "Cancel a schedule",
                "Cancels an active schedule of the user. Find the ID with schedule_list first.",
                ToolJson.Schema(
                    """
                    {
                      "type": "object",
                      "properties": { "schedule_id": { "type": "string" } },
                      "required": ["schedule_id"]
                    }
                    """
                ),
                ReadOnly: false
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            if (ToolJson.Text(arguments, IdArgument) is not { } id)
                return Error("Give the schedule ID.");
            var cancelled = await WithStoreAsync(scopes, store =>
                store.CancelAsync(user.Guild, user.User, id, user.User, cancellationToken)
            );
            return cancelled
                ? new("Cancelled.")
                : Error("The user has no active schedule with this ID in this guild.");
        }

        /// <summary>The text of the schedule, when it is an active schedule of the
        /// user.</summary>
        public async Task<IReadOnlyList<string?>?> ShownAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            if (ToolJson.Text(arguments, IdArgument) is not { } id)
                return null;
            var row = await WithStoreAsync(scopes, store =>
                store.GetAsync(user.Guild, id, cancellationToken)
            );
            return row is { State: ScheduleState.Active } && row.UserId == (long)user.User
                ? [row.Text]
                : null;
        }
    }
}
