using System.Globalization;
using System.Text.Json;
using Optio.Discord;
using Optio.Schedules;
using Optio.Storage;

namespace Optio.Harness;

/// <summary>
/// The schedule tools of Optio (#141). A user makes, lists, and cancels the own reminders in the
/// guild of the query. The arguments of each target are fixed when the user makes the reminder.
/// Optio examines the permissions of each target then, and again at each run.
/// </summary>
internal static class ScheduleTools
{
    /// <summary>The most targets of one schedule.</summary>
    public const int MaxTargets = 5;

    public const string IdArgument = "schedule_id";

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

    /// <summary>The repeat as a text for the user, for example <c>each 6 hours</c>.</summary>
    private static string RepeatText(ScheduleRepeat repeat, int? hours) =>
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

    /// <summary>The names of the targets of a schedule. No target: a direct message to the
    /// owner.</summary>
    private static async Task<List<string>> TargetNamesAsync(
        MessageTargets targets,
        ToolUser user,
        IReadOnlyList<ScheduleTarget> list,
        CancellationToken cancellationToken
    )
    {
        List<string> names = [];
        foreach (var target in list.Count == 0 ? [new(ScheduleTargetKind.Direct)] : list)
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
            text = row.Text,
            next_run = row.NextRun.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            next_run_local = local.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            local_weekday = local.DayOfWeek.ToString(),
            time_zone = row.TimeZone,
            repeat = RepeatText(row.Repeat, row.RepeatHours),
            targets = await TargetNamesAsync(targets, user, row.TargetList(), cancellationToken),
        };
    }

    internal sealed class Create(IServiceScopeFactory scopes, MessageTargets targets)
        : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "schedule_create",
                "Create a reminder",
                "Creates a reminder: Optio sends the text at a time, one time, or again each day, "
                    + "each week, or each N hours. first_run is the local date and time in "
                    + "time_zone. Without time_zone, the zone is the zone of the user, else UTC. "
                    + "With no target, the reminder is a direct message to the user. A channel "
                    + "target needs a channel from discord_list_channels and roles from "
                    + "discord_list_roles. A stream target goes to the user, to a member from "
                    + "discord_find_member, or to each member with everyone true. Optio examines "
                    + "the permissions now and at each run.",
                ToolJson.Schema(
                    $$"""
                    {
                      "type": "object",
                      "properties": {
                        "text": {
                          "type": "string",
                          "description": "The text, {{ScheduleStore.MaxText}} characters at most."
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
                          "description": "{{MaxTargets}} targets at most. None: a direct message.",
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
            foreach (var target in schedule.Targets!)
            {
                if (await targets.CheckTargetAsync(member, target, cancellationToken) is { } cause)
                    return Error(cause);
            }
            var (row, denied) = await WithStoreAsync(scopes, store =>
                store.CreateAsync(schedule, cancellationToken)
            );
            return row is null
                ? Error(denied!)
                : new(ToolJson.Serialize(await ViewAsync(targets, user, row, cancellationToken)));
        }

        /// <summary>The text, the first run in the zone of the user who asks, the repeat, and the
        /// name of each target. Null for arguments that the call refuses.</summary>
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
            return
            [
                schedule.Text,
                local.ToString("ddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                RepeatText(schedule.Repeat, schedule.RepeatHours),
                .. await TargetNamesAsync(targets, user, schedule.Targets!, cancellationToken),
            ];
        }

        /// <summary>The schedule of the arguments, or the cause of a refusal. The store examines
        /// the time, the repeat, and the limits.</summary>
        internal static (NewSchedule? Schedule, string? Error) Parse(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments
        )
        {
            if (DiscordTools.MessageText(arguments) is not { } text)
                return (
                    null,
                    $"The text of a reminder has 1 to {ScheduleStore.MaxText} characters."
                );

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

            var (list, error) = Targets(user, arguments);
            if (list is null)
                return (null, error);
            return (
                new NewSchedule(
                    user.Guild,
                    user.User,
                    ScheduleKind.Reminder,
                    text,
                    firstRun,
                    repeat,
                    repeat == ScheduleRepeat.Hours ? hours : null,
                    zone,
                    list
                ),
                null
            );
        }

        /// <summary>The targets of the arguments with no duplicate, or the cause of a
        /// refusal.</summary>
        private static (List<ScheduleTarget>? Targets, string? Error) Targets(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments
        )
        {
            if (!arguments.TryGetValue("targets", out var value))
                return ([], null);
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
                ? (null, $"A reminder has {MaxTargets} targets at most.")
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
                "Lists the active reminders that the user made with schedule_create in this "
                    + "guild, by the next run, with their IDs, texts, repeats, and targets. It "
                    + "holds no plans, runs, or events of the guild.",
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
                store.CancelAsync(user.Guild, user.User, id, cancellationToken)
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
