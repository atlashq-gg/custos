using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Storage;

namespace Optio.Queries;

/// <summary>
/// The texts of the usage commands, from the usage rows in the window: <c>/optio usage</c> for a
/// member, <c>/optioadmin usage</c> for a guild administrator, and <c>/optioctl usage</c> for an
/// operator. A member sees percents only. A guild administrator sees the use in the guild only,
/// not the cap of a user, which shows the use in other guilds.
/// </summary>
/// <remarks>The command modules are public, so the constructor takes public types only. The
/// member directory needs the stream: without it, the text of a member says that Discord did not
/// answer.</remarks>
public sealed class UsageReport(
    OptioDbContext db,
    GuildSettingsStore settings,
    OperatorLimitStore operatorLimits,
    IOptions<OptioOptions> options,
    TimeProvider time,
    IServiceProvider services
)
{
    private readonly UsageWindow _window = new(options, time);
    private readonly IMemberDirectory? _members = services.GetService<IMemberDirectory>();

    /// <summary>The guilds with the most use in the text of the operator.</summary>
    public const int TopGuilds = 5;

    /// <summary>The use of the member in the guild, as percents of the limits.</summary>
    internal async Task<string> MemberAsync(
        ulong guild,
        ulong user,
        MemberAccess member,
        CancellationToken cancellationToken
    )
    {
        var guildSettings = await settings.GetAsync(guild, cancellationToken);
        if (!MemberLimit.CanAsk(guildSettings, member))
            return "You have no role that may ask Optio in this guild.";

        var limits = await operatorLimits.GetAsync(guild, user, cancellationToken);
        var rows = _window.Rows(db);
        LimitUse[] own =
        [
            await _window.MeasureAsync(
                InGuild(rows, guild, user),
                MemberLimit.Of(guildSettings, member, user).Tokens,
                cancellationToken
            ),
            await _window.MeasureAsync(OfUser(rows, user), limits.UserCap, cancellationToken),
        ];
        own = [.. own.Where(u => u.Limit is not null)];
        List<string> lines = [];
        if (own.Length == 0)
        {
            lines.Add("You have no limit of your own.");
        }
        else if (own.Where(u => u.IsFull).MaxBy(u => u.Reset) is { } full)
        {
            lines.Add(Text($"Your hourly quota is used. Try again in {Minutes(full)} min."));
        }
        else
        {
            var highest = own.MaxBy(u => u.Percent)!;
            lines.Add(
                Text($"Your use in the last hour: {highest.Percent}%.")
                    + (highest.Reset is null ? "" : Text($" Resets in {Minutes(highest)} min."))
            );
        }

        var pool = await _window.MeasureAsync(
            OfGuild(rows, guild),
            limits.GuildPool,
            cancellationToken
        );
        if (pool.Limit is not null)
            lines.Add(Text($"Guild pool: {pool.Percent}%."));
        return string.Join('\n', lines);
    }

    /// <summary>The use of the guild against its pool, and with <paramref name="user"/>, the use
    /// of that member in the guild against the member limit.</summary>
    internal async Task<string> AdminAsync(
        ulong guild,
        ulong? user,
        CancellationToken cancellationToken
    )
    {
        var rows = _window.Rows(db);
        var pool = await _window.MeasureAsync(
            OfGuild(rows, guild),
            await operatorLimits.GetAsync(OperatorScope.Guild, guild, cancellationToken),
            cancellationToken
        );
        List<string> lines =
        [
            Text($"Guild use in the last hour: {Tokens(pool)}{NoLimit(pool, " No pool.")}"),
        ];
        if (user is not { } id)
            return lines[0];

        var member = _members is null
            ? MemberAccess.Not(MemberState.Unavailable)
            : await _members.AccessAsync(guild, id, cancellationToken);
        switch (member.State)
        {
            case MemberState.Member:
                var limit = MemberLimit.Of(
                    await settings.GetAsync(guild, cancellationToken),
                    member,
                    id
                );
                var use = await _window.MeasureAsync(
                    InGuild(rows, guild, id),
                    limit.Tokens,
                    cancellationToken
                );
                lines.Add(Text($"<@{id}> in this guild: {Tokens(use)} {Source(limit)}"));
                break;
            case MemberState.NotMember:
                lines.Add(Text($"<@{id}> is not a member of this guild."));
                break;
            default:
                lines.Add("Discord did not answer. Ask again later.");
                break;
        }
        return string.Join('\n', lines);
    }

    /// <summary>With no option, the use of all guilds and the guilds with the most use. Else the
    /// use of <paramref name="guild"/> against its pool, and of <paramref name="user"/> in all
    /// guilds against the cap.</summary>
    internal async Task<string> OperatorAsync(
        ulong? guild,
        ulong? user,
        CancellationToken cancellationToken
    )
    {
        var rows = _window.Rows(db);
        List<string> lines = [];
        if (guild is null && user is null)
        {
            var total = await UsageWindow.Tokens(rows).SumAsync(u => u.Tokens, cancellationToken);
            lines.Add(Text($"All guilds in the last hour: {total:N0} tokens."));
            var top = await rows.GroupBy(u => u.GuildId)
                .Select(g => new
                {
                    Guild = g.Key,
                    Tokens = g.Sum(u => u.InputTokens + u.OutputTokens + u.CacheWriteTokens),
                })
                .OrderByDescending(g => g.Tokens)
                .Take(TopGuilds)
                .ToListAsync(cancellationToken);
            foreach (var entry in top)
            {
                var pool = await operatorLimits.GetAsync(
                    OperatorScope.Guild,
                    (ulong)entry.Guild,
                    cancellationToken
                );
                lines.Add(GuildLine((ulong)entry.Guild, new LimitUse(entry.Tokens, pool, null)));
            }
            return string.Join('\n', lines);
        }

        if (guild is { } guildId)
        {
            var pool = await _window.MeasureAsync(
                OfGuild(rows, guildId),
                await operatorLimits.GetAsync(OperatorScope.Guild, guildId, cancellationToken),
                cancellationToken
            );
            lines.Add(GuildLine(guildId, pool));
        }
        if (user is { } userId)
        {
            var cap = await _window.MeasureAsync(
                OfUser(rows, userId),
                await operatorLimits.GetAsync(OperatorScope.User, userId, cancellationToken),
                cancellationToken
            );
            lines.Add(Text($"<@{userId}> in all guilds: {Tokens(cap)}{NoLimit(cap, " No cap.")}"));
        }
        return string.Join('\n', lines);
    }

    private static string GuildLine(ulong guild, LimitUse use) =>
        Text($"Guild {guild}: ") + Tokens(use) + NoLimit(use, " No pool.");

    private static string NoLimit(LimitUse use, string text) => use.Limit is null ? text : "";

    /// <summary>"N tokens of L (P%)." or "N tokens.".</summary>
    private static string Tokens(LimitUse use) =>
        use.Limit is { } limit
            ? Text($"{use.Used:N0} tokens of {limit:N0} ({use.Percent}%).")
            : Text($"{use.Used:N0} tokens.");

    private static string Source(MemberLimit limit) =>
        limit.Source switch
        {
            LimitSource.Own => "Own limit.",
            LimitSource.Role => Text($"Limit of role <@&{limit.Role}>."),
            LimitSource.Administrator => "Administrator: no limit.",
            _ => "No limit.",
        };

    private static int Minutes(LimitUse use) => UsageWindow.Minutes(use.Reset ?? TimeSpan.Zero);

    private static IQueryable<QueryUsageRow> InGuild(
        IQueryable<QueryUsageRow> rows,
        ulong guild,
        ulong user
    ) => rows.Where(u => u.GuildId == (long)guild && u.UserId == (long)user);

    private static IQueryable<QueryUsageRow> OfUser(IQueryable<QueryUsageRow> rows, ulong user) =>
        rows.Where(u => u.UserId == (long)user);

    private static IQueryable<QueryUsageRow> OfGuild(IQueryable<QueryUsageRow> rows, ulong guild) =>
        rows.Where(u => u.GuildId == (long)guild);

    private static string Text(FormattableString text) =>
        text.ToString(CultureInfo.InvariantCulture);
}
