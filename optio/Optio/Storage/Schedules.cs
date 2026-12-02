using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Optio.Schedules;

namespace Optio.Storage;

/// <summary>What a schedule does at each run.</summary>
public enum ScheduleKind
{
    /// <summary>It sends its text.</summary>
    Reminder,

    /// <summary>It asks its text as a question, for its owner.</summary>
    Query,
}

/// <summary>The state of a schedule.</summary>
public enum ScheduleState
{
    /// <summary>It has a next run.</summary>
    Active,

    /// <summary>It has no more runs.</summary>
    Done,

    /// <summary>Its owner or a moderator cancelled it.</summary>
    Cancelled,
}

/// <summary>Where a reminder goes.</summary>
public enum ScheduleTargetKind
{
    /// <summary>A direct message to the owner.</summary>
    Direct,

    /// <summary>A message to a text channel or a public thread.</summary>
    Channel,

    /// <summary>A stream message to one member: the owner or another member.</summary>
    StreamUser,

    /// <summary>A stream message to each member of the guild.</summary>
    StreamGuild,
}

/// <summary>A target of a reminder, with its fixed arguments: the channel, the roles to mention
/// and silent or not for <see cref="ScheduleTargetKind.Channel"/>, and the member for
/// <see cref="ScheduleTargetKind.StreamUser"/>.</summary>
public sealed record ScheduleTarget(
    ScheduleTargetKind Kind,
    ulong? ChannelId = null,
    ulong[]? RoleIds = null,
    bool Silent = false,
    ulong? UserId = null
)
{
    private static readonly ScheduleTarget[] Owner = [new(ScheduleTargetKind.Direct)];

    /// <summary>The targets of a run of a schedule of <paramref name="kind"/>. A reminder with no
    /// target goes to its owner in a direct message. A scheduled query sends no answer, so it has
    /// no target (#212): a row of an older version can still hold some.</summary>
    internal static IReadOnlyList<ScheduleTarget> OfRun(
        ScheduleKind kind,
        IReadOnlyList<ScheduleTarget> targets
    ) =>
        kind == ScheduleKind.Query ? []
        : targets.Count == 0 ? Owner
        : targets;
}

/// <summary>A schedule of a member in a guild (#141).</summary>
public sealed class ScheduleRow
{
    /// <summary>8 lowercase letters and digits, for example <c>k7m2q9xa</c>.</summary>
    public required string Id { get; init; }

    public required long GuildId { get; init; }

    /// <summary>The Discord user ID of the owner.</summary>
    public required long UserId { get; init; }

    public required ScheduleKind Kind { get; init; }

    /// <summary>The text of a reminder, or the question of a scheduled query.</summary>
    public required string Text { get; init; }

    /// <summary>The IANA time zone of the daily and the weekly runs.</summary>
    public required string TimeZone { get; init; }

    public required DateTimeOffset FirstRun { get; init; }

    public required ScheduleRepeat Repeat { get; init; }

    /// <summary>The hours between two runs of <see cref="ScheduleRepeat.Hours"/>.</summary>
    public int? RepeatHours { get; init; }

    /// <summary>The targets of a reminder as JSON (<see cref="ScheduleTarget"/>). Empty: a direct
    /// message to the owner.</summary>
    public string Targets { get; init; } = "[]";

    /// <summary>The names of the write tools that each run of a scheduled query calls with no
    /// question, as the model gets them, for example <c>optio_discord_dm_me</c>.</summary>
    public string[] ApprovedTools { get; init; } = [];

    public required ScheduleState State { get; set; }

    /// <summary>The time of the next run while the schedule is active.</summary>
    public required DateTimeOffset NextRun { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastRun { get; set; }

    /// <summary>The outcome of the last run, for example <c>ok</c> or <c>failed</c>.</summary>
    public string? LastOutcome { get; set; }

    internal static readonly JsonSerializerOptions TargetJson = new(JsonSerializerDefaults.Web);

    internal IReadOnlyList<ScheduleTarget> TargetList() =>
        JsonSerializer.Deserialize<List<ScheduleTarget>>(Targets, TargetJson) ?? [];

    internal ScheduleRule Rule() =>
        new(FirstRun, Repeat, RepeatHours, TimeZoneInfo.FindSystemTimeZoneById(TimeZone));
}

/// <summary>A schedule that a member asks for.</summary>
internal sealed record NewSchedule(
    ulong Guild,
    ulong User,
    ScheduleKind Kind,
    string Text,
    DateTimeOffset FirstRun,
    ScheduleRepeat Repeat,
    int? RepeatHours,
    string TimeZone,
    IReadOnlyList<ScheduleTarget>? Targets = null,
    IReadOnlyList<string>? ApprovedTools = null
);

/// <summary>A run that the scheduler claimed: the schedule, and the time at which the run was
/// due.</summary>
internal sealed record ScheduledRun(
    string Id,
    ulong Guild,
    ulong User,
    ScheduleKind Kind,
    string Text,
    DateTimeOffset Due,
    IReadOnlyList<ScheduleTarget> Targets,
    IReadOnlyList<string> ApprovedTools,
    string TimeZone
);

/// <summary>
/// Reads and writes the schedules. A member has at most
/// <see cref="OptioOptions.MaxSchedulesPerUser"/> active schedules in a guild. A recurring
/// schedule repeats each <see cref="OptioOptions.MinRepeatMinutes"/> at most often. Each run is at
/// the start of a minute. Each run runs at most once: <see cref="ClaimDueAsync"/> moves the next
/// run forward before the run. Each cancel writes an audit line.
/// </summary>
internal sealed partial class ScheduleStore(
    OptioDbContext db,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<ScheduleStore> logger
)
{
    /// <summary>The longest text of a schedule: the limit of a stream message and of a
    /// query.</summary>
    public const int MaxText = 500;

    private const string IdAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>Makes a schedule. Gives the row, or the cause of a refusal as a text for the
    /// user.</summary>
    public async Task<(ScheduleRow? Row, string? Error)> CreateAsync(
        NewSchedule schedule,
        CancellationToken cancellationToken
    )
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        if (schedule.Text.Trim().Length is 0 or > MaxText)
            return (null, $"The text of a schedule has 1 to {MaxText} characters.");
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(schedule.TimeZone, out var zone))
            return (null, $"The time zone {schedule.TimeZone} is not known.");
        // A run is at the start of a minute, so that the scheduler starts it in that minute.
        var firstRun = Minute(schedule.FirstRun.ToUniversalTime());
        if (firstRun <= now)
            return (null, "The first run must be in the future.");
        if (schedule.Repeat == ScheduleRepeat.Hours && schedule.RepeatHours is not > 0)
            return (null, "A repeat in hours needs the number of hours.");
        var rule = new ScheduleRule(
            firstRun,
            schedule.Repeat,
            schedule.Repeat == ScheduleRepeat.Hours ? schedule.RepeatHours : null,
            zone
        );
        if (rule.Interval < TimeSpan.FromMinutes(o.MinRepeatMinutes))
            return (null, $"The shortest repeat is {o.MinRepeatMinutes} minutes.");
        var active = await db.Schedules.CountAsync(
            s =>
                s.GuildId == (long)schedule.Guild
                && s.UserId == (long)schedule.User
                && s.State == ScheduleState.Active,
            cancellationToken
        );
        if (active >= o.MaxSchedulesPerUser)
        {
            return (
                null,
                $"The member has {active} active schedules in this guild, the most that Optio "
                    + "permits. Cancel one first."
            );
        }

        for (var attempt = 0; ; attempt++)
        {
            var row = new ScheduleRow
            {
                Id = RandomNumberGenerator.GetString(IdAlphabet, 8),
                GuildId = (long)schedule.Guild,
                UserId = (long)schedule.User,
                Kind = schedule.Kind,
                Text = schedule.Text.Trim(),
                TimeZone = schedule.TimeZone,
                FirstRun = firstRun,
                Repeat = schedule.Repeat,
                RepeatHours = rule.RepeatHours,
                Targets = JsonSerializer.Serialize(schedule.Targets ?? [], ScheduleRow.TargetJson),
                ApprovedTools = [.. schedule.ApprovedTools ?? []],
                State = ScheduleState.Active,
                NextRun = firstRun,
                CreatedAt = now,
            };
            db.Schedules.Add(row);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return (row, null);
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                // Another schedule has the ID: try a new one.
                db.Entry(row).State = EntityState.Detached;
            }
        }
    }

    /// <summary>The start of the minute of <paramref name="time"/>, or of the next minute when
    /// it has seconds.</summary>
    internal static DateTimeOffset Minute(DateTimeOffset time)
    {
        var rest = time.Ticks % TimeSpan.TicksPerMinute;
        return rest == 0 ? time : time.AddTicks(TimeSpan.TicksPerMinute - rest);
    }

    /// <summary>The schedules of a guild that are active, of one member or of all, by the next
    /// run.</summary>
    public Task<List<ScheduleRow>> ListAsync(
        ulong guild,
        ulong? user,
        CancellationToken cancellationToken
    ) =>
        db
            .Schedules.AsNoTracking()
            .Where(s =>
                s.GuildId == (long)guild
                && (user == null || s.UserId == (long)user)
                && s.State == ScheduleState.Active
            )
            .OrderBy(s => s.NextRun)
            .ToListAsync(cancellationToken);

    /// <summary>The schedule with the ID in the guild, or null.</summary>
    public Task<ScheduleRow?> GetAsync(
        ulong guild,
        string id,
        CancellationToken cancellationToken
    ) =>
        db
            .Schedules.AsNoTracking()
            .SingleOrDefaultAsync(s => s.GuildId == (long)guild && s.Id == id, cancellationToken);

    /// <summary>Cancels an active schedule of the guild, of the member <paramref name="user"/>
    /// or of any member. <paramref name="actor"/> is the user who cancels: the owner or a
    /// moderator. False when the guild has no such active schedule.</summary>
    public async Task<bool> CancelAsync(
        ulong guild,
        ulong? user,
        string id,
        ulong actor,
        CancellationToken cancellationToken
    )
    {
        var cancelled =
            await db
                .Schedules.Where(s =>
                    s.GuildId == (long)guild
                    && (user == null || s.UserId == (long)user)
                    && s.Id == id
                    && s.State == ScheduleState.Active
                )
                .ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.State, ScheduleState.Cancelled),
                    cancellationToken
                ) == 1;
        if (cancelled)
            LogCancelled(logger, id, guild, actor);
        return cancelled;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: the schedule {Id} of guild {GuildId} was cancelled by user {UserId}"
    )]
    private static partial void LogCancelled(
        ILogger logger,
        string id,
        ulong guildId,
        ulong userId
    );

    /// <summary>
    /// Claims up to <paramref name="limit"/> due runs. Each claimed schedule gets its next run
    /// after now, or the state <see cref="ScheduleState.Done"/>, before the run starts. Thus a
    /// recurring schedule that missed runs runs one time, and continues at its next time. A row
    /// that another instance claims at the same time is not claimed here.
    /// </summary>
    public async Task<List<ScheduledRun>> ClaimDueAsync(
        int limit,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var active = ScheduleState.Active.ToString();
        var rows = await db
            .Schedules.FromSql(
                $"""
                SELECT * FROM schedules
                WHERE state = {active} AND next_run <= {now}
                ORDER BY next_run
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
                """
            )
            .ToListAsync(cancellationToken);
        List<ScheduledRun> runs = [];
        foreach (var row in rows)
        {
            runs.Add(
                new(
                    row.Id,
                    (ulong)row.GuildId,
                    (ulong)row.UserId,
                    row.Kind,
                    row.Text,
                    row.NextRun,
                    row.TargetList(),
                    row.ApprovedTools,
                    row.TimeZone
                )
            );
            if (row.Rule().Next(now) is { } next)
                row.NextRun = next;
            else
                row.State = ScheduleState.Done;
            row.LastRun = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return runs;
    }

    /// <summary>Keeps the outcome of the last run of a schedule.</summary>
    public Task FinishAsync(string id, string outcome, CancellationToken cancellationToken) =>
        db
            .Schedules.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastOutcome, outcome), cancellationToken);
}
