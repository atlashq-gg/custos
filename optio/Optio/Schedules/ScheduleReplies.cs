using System.Globalization;
using System.Text;
using Optio.Discord;
using Optio.Harness;
using Optio.Storage;

namespace Optio.Schedules;

/// <summary>
/// The replies of the Discord commands of the schedules (#141): <c>/optio schedules</c> for the
/// owner, and <c>/optiomod schedules</c> for a moderator. A list shows the active schedules. A
/// view shows one schedule in any state. A cancel by a moderator sends the owner a direct message
/// with the schedule and the reason, without the name of the moderator.
/// </summary>
internal sealed partial class ScheduleReplies(
    IServiceScopeFactory scopes,
    MessageTargets targets,
    IDiscordMessenger discord,
    ILogger<ScheduleReplies> logger
)
{
    /// <summary>The most schedules in a list.</summary>
    public const int MaxListed = 20;

    /// <summary>The longest text of a schedule in a line of a list.</summary>
    private const int MaxLineText = 80;

    /// <summary>The reply of <paramref name="work"/>. Without the query, Optio has no
    /// schedules.</summary>
    public static async Task<string> ReplyAsync(
        IServiceProvider services,
        Func<ScheduleReplies, Task<string>> work
    ) =>
        services.GetService<ScheduleReplies>() is { } replies
            ? await work(replies)
            : "Optio has no schedules in this deployment.";

    /// <summary>The active schedules of the owner in the guild.</summary>
    public async Task<string> OwnerListAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    ) =>
        List(
            await WithStoreAsync(store => store.ListAsync(guild, user, cancellationToken)),
            owners: false,
            "You have no active schedule in this guild."
        );

    /// <summary>The active schedules of the guild, or of one member.</summary>
    public async Task<string> ModeratorListAsync(
        ulong guild,
        ulong? user,
        CancellationToken cancellationToken
    ) =>
        List(
            await WithStoreAsync(store => store.ListAsync(guild, user, cancellationToken)),
            owners: true,
            "No active schedule matches."
        );

    /// <summary>
    /// The active schedules of the guild whose text or question holds <paramref name="text"/>, or
    /// whose targets hold a channel, a role, or a member whose name holds it. A member matches
    /// when the name starts with the text (the search of Discord). Case does not matter.
    /// </summary>
    public async Task<string> SearchAsync(
        ulong guild,
        string text,
        CancellationToken cancellationToken
    )
    {
        text = text.Trim();
        var rows = await WithStoreAsync(store => store.ListAsync(guild, null, cancellationToken));
        HashSet<ulong> ids = [];
        if (discord.Guild(guild)?.Guild is { } known)
        {
            ids.UnionWith(
                ChannelPermissions
                    .Targets(known)
                    .Where(c => Holds(ChannelPermissions.Name(c), text))
                    .Select(c => c.Id)
            );
            ids.UnionWith(known.Roles.Values.Where(r => Holds(r.Name, text)).Select(r => r.Id));
        }
        try
        {
            ids.UnionWith(
                (await discord.FindMembersAsync(guild, text, cancellationToken)).Select(m =>
                    m.UserId
                )
            );
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // The search goes on with the texts and the names of the channels and the roles.
            LogMemberSearchFailed(logger, e, guild);
        }
        return List(
            [
                .. rows.Where(row =>
                    Holds(row.Text, text)
                    || row.TargetList()
                        .Any(t =>
                            t.ChannelId is { } channel && ids.Contains(channel)
                            || (t.RoleIds ?? []).Any(ids.Contains)
                            || t.UserId is { } member && ids.Contains(member)
                        )
                ),
            ],
            owners: true,
            "No active schedule matches."
        );
    }

    /// <summary>The full schedule of the owner, or a refusal when the owner has no schedule with
    /// the ID in the guild.</summary>
    public async Task<string> OwnerViewAsync(
        ulong guild,
        ulong user,
        string id,
        CancellationToken cancellationToken
    ) =>
        await WithStoreAsync(store => store.GetAsync(guild, id.Trim(), cancellationToken))
            is { } row
        && row.UserId == (long)user
            ? await ViewAsync(row, owner: false, cancellationToken)
            : "You have no schedule with this ID in this guild.";

    /// <summary>The full schedule with its owner, or a refusal when the guild has no schedule
    /// with the ID.</summary>
    public async Task<string> ModeratorViewAsync(
        ulong guild,
        string id,
        CancellationToken cancellationToken
    ) =>
        await WithStoreAsync(store => store.GetAsync(guild, id.Trim(), cancellationToken))
            is { } row
            ? await ViewAsync(row, owner: true, cancellationToken)
            : "This guild has no schedule with this ID.";

    /// <summary>Cancels an active schedule of the owner, with no question: the command is an
    /// explicit action of the owner.</summary>
    public async Task<string> OwnerCancelAsync(
        ulong guild,
        ulong user,
        string id,
        CancellationToken cancellationToken
    ) =>
        await WithStoreAsync(store =>
            store.CancelAsync(guild, user, id.Trim(), user, cancellationToken)
        )
            ? $"Optio cancelled the schedule `{id.Trim()}`."
            : "You have no active schedule with this ID in this guild.";

    /// <summary>Cancels an active schedule of the guild, and sends the owner a direct message
    /// with the schedule and the reason.</summary>
    public async Task<string> ModeratorCancelAsync(
        ulong guild,
        string guildName,
        string id,
        string reason,
        ulong moderator,
        CancellationToken cancellationToken
    )
    {
        id = id.Trim();
        reason = reason.Trim();
        var (row, cancelled) = await WithStoreAsync(async store =>
        {
            var row = await store.GetAsync(guild, id, cancellationToken);
            return (
                row,
                row is not null
                    && await store.CancelAsync(guild, null, id, moderator, cancellationToken)
            );
        });
        if (!cancelled)
            return "This guild has no active schedule with this ID.";

        var owner = (ulong)row!.UserId;
        var reply = $"Optio cancelled the schedule `{id}` of <@{owner}>.";
        try
        {
            await discord.DirectAsync(
                owner,
                MessageTargets.DiscordText(
                    $"A moderator cancelled your schedule {id} in the guild {guildName}: "
                        + $"{Line(row.Text)}\nReason: {reason}"
                ),
                cancellationToken
            );
            return reply;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogNoticeFailed(logger, e, id);
            return reply + " Optio could not send a direct message to the owner.";
        }
    }

    /// <summary>A schedule in full. <paramref name="owner"/>: the view names the owner, and the
    /// targets are named as the owner sees them.</summary>
    private async Task<string> ViewAsync(
        ScheduleRow row,
        bool owner,
        CancellationToken cancellationToken
    )
    {
        var text = new StringBuilder(
            $"Schedule `{row.Id}`: {ScheduleTools.KindName(row.Kind)}, "
                + $"{row.State.ToString().ToLowerInvariant()}."
        );
        if (owner)
            text.Append(CultureInfo.InvariantCulture, $"\nOwner: <@{row.UserId}>");
        text.Append(row.Kind == ScheduleKind.Query ? "\nQuestion: " : "\nText: ").Append(row.Text);
        text.Append(
            $"\nRepeat: {ScheduleTools.RepeatText(row.Repeat, row.RepeatHours)}. "
                + $"Time zone: {row.TimeZone}."
        );
        if (row.State == ScheduleState.Active)
            text.Append("\nNext run: ").Append(Time(row.NextRun));
        if (row.LastRun is { } last)
        {
            text.Append("\nLast run: ").Append(Time(last));
            if (row.LastOutcome is { } outcome)
                text.Append(", ").Append(outcome);
        }
        List<string> names = [];
        foreach (var target in ScheduleTarget.OfRun(row.Kind, row.TargetList()))
        {
            names.Add(
                await targets.DescribeAsync(
                    (ulong)row.GuildId,
                    (ulong)row.UserId,
                    target,
                    cancellationToken
                )
            );
        }
        // A scheduled query has no targets (#212).
        if (names.Count > 0)
        {
            text.Append(owner ? "\nTargets of the owner: " : "\nTargets: ").AppendJoin("; ", names);
        }
        if (row.ApprovedTools.Length > 0)
            text.Append("\nApproved tools: ").AppendJoin(", ", row.ApprovedTools);
        return MessageTargets.DiscordText(text.ToString());
    }

    /// <summary>A list of schedules by the next run, <see cref="MaxListed"/> at most.</summary>
    private static string List(IReadOnlyList<ScheduleRow> rows, bool owners, string none)
    {
        if (rows.Count == 0)
            return none;
        var text = new StringBuilder(
            string.Create(CultureInfo.InvariantCulture, $"Active schedules: {rows.Count}.")
        );
        foreach (var row in rows.Take(MaxListed))
        {
            text.Append(
                $"\n- `{row.Id}` {ScheduleTools.KindName(row.Kind)}, next run {Time(row.NextRun)}"
            );
            if (owners)
                text.Append(CultureInfo.InvariantCulture, $", <@{row.UserId}>");
            text.Append(": ").Append(Line(row.Text));
        }
        if (rows.Count > MaxListed)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"\nThe list shows the first {MaxListed}. View a schedule for the full text."
            );
        }
        return MessageTargets.DiscordText(text.ToString());
    }

    /// <summary>A text on one line, cut to <see cref="MaxLineText"/> characters.</summary>
    private static string Line(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= MaxLineText ? text : text[..(MaxLineText - 1)] + "…";
    }

    private static string Time(DateTimeOffset time) =>
        string.Create(CultureInfo.InvariantCulture, $"<t:{time.ToUnixTimeSeconds()}:f>");

    private static bool Holds(string value, string text) =>
        value.Contains(text, StringComparison.OrdinalIgnoreCase);

    private async Task<T> WithStoreAsync<T>(Func<ScheduleStore, Task<T>> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ScheduleStore>());
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The member search of guild {GuildId} for a schedule search failed"
    )]
    private static partial void LogMemberSearchFailed(
        ILogger logger,
        Exception exception,
        ulong guildId
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The owner of the schedule {Id} did not get the notice of a cancel"
    )]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string id);
}
