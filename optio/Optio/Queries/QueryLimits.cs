using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Storage;

namespace Optio.Queries;

/// <summary>The result of <see cref="QueryLimits.CheckAsync"/>: a refusal, or null and the
/// highest use of a limit at the notice level or more.</summary>
internal sealed record LimitCheck(QueryOutcome? Refusal, QuotaUse? Highest);

/// <summary>The use of a limit in percent, the time until it falls below the notice level, and
/// whether the limit is the pool of the guild.</summary>
internal sealed record QuotaUse(int Percent, TimeSpan Reset, bool Guild)
{
    /// <summary>The reference of the notice of the quota.</summary>
    public const string Reference = "quota";

    public string Text =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{(Guild ? "Guild quota" : "Quota")} {Percent}%. "
                + $"Resets in {QueryLimits.Minutes(Reset)} min."
        );
}

/// <summary>
/// The access and the token limits of a query: the query roles of the guild, the limit of the
/// member, the cap of the user in all guilds, and the pool of the guild, each in a sliding hour.
/// The use comes from the usage rows: input, output, and cache write tokens. Cache reads are
/// free. Optio knows the tokens of a query only after the model answers, so it admits a query
/// while the use is below each limit, and one query can go over a limit.
/// </summary>
internal sealed partial class QueryLimits(
    IMemberDirectory members,
    IServiceScopeFactory scopes,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<QueryLimits> logger
)
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private const string UserText = "Your hourly quota is used. Try again in {0} min.";
    private const string GuildText = "The guild quota is used. Try again in {0} min.";

    /// <summary>A refusal, or the admission with the highest use at the notice level or
    /// more.</summary>
    public async Task<LimitCheck> CheckAsync(
        QueryClient client,
        CancellationToken cancellationToken
    )
    {
        var member = await members.AccessAsync(client.Guild, client.User, cancellationToken);
        switch (member.State)
        {
            case MemberState.NotMember:
                return Refuse(
                    StatusCodes.Status403Forbidden,
                    "You are not a member of this guild."
                );
            case MemberState.NoBot:
                return Refuse(StatusCodes.Status403Forbidden, "Optio is not in this guild.");
            case MemberState.Unavailable:
                return Refuse(
                    StatusCodes.Status503ServiceUnavailable,
                    "Discord did not answer. Ask again later."
                );
        }

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        try
        {
            var settings = await services
                .GetRequiredService<GuildSettingsStore>()
                .GetAsync(client.Guild, cancellationToken);
            if (
                !member.IsAdministrator
                && !member.RoleIds.Any(settings.Access.QueryRoleIds.Contains)
            )
            {
                return Refuse(
                    StatusCodes.Status403Forbidden,
                    "You have no role that may ask Optio in this guild."
                );
            }

            var operatorLimits = await services
                .GetRequiredService<OperatorLimitStore>()
                .GetAsync(client.Guild, client.User, cancellationToken);
            var since = time.GetUtcNow() - Window;
            var uses = services
                .GetRequiredService<OptioDbContext>()
                .QueryUsage.AsNoTracking()
                .Where(u => u.At > since);
            (long? Limit, IQueryable<QueryUsageRow> Rows, bool Guild)[] limits =
            [
                (
                    MemberLimit(settings, member, client.User),
                    uses.Where(u =>
                        u.GuildId == (long)client.Guild && u.UserId == (long)client.User
                    ),
                    false
                ),
                (operatorLimits.UserCap, uses.Where(u => u.UserId == (long)client.User), false),
                (operatorLimits.GuildPool, uses.Where(u => u.GuildId == (long)client.Guild), true),
            ];

            var level = options.Value.NoticePercent / 100.0;
            (TimeSpan Wait, bool Guild)? longest = null;
            QuotaUse? highest = null;
            foreach (var (limit, rows, guild) in limits)
            {
                if (limit is not { } tokens)
                    continue;
                var use = rows.Select(u => new Use
                {
                    At = u.At,
                    Tokens = u.InputTokens + u.OutputTokens + u.CacheWriteTokens,
                });
                var used = await use.SumAsync(u => u.Tokens, cancellationToken);
                if (used >= tokens)
                {
                    var wait = await WaitAsync(use, used, tokens, cancellationToken);
                    if (longest is null || wait > longest.Value.Wait)
                        longest = (wait, guild);
                }
                else if (used >= tokens * level)
                {
                    var percent = (int)(used * 100 / tokens);
                    if (highest is null || percent > highest.Percent)
                    {
                        var reset = await WaitAsync(use, used, tokens * level, cancellationToken);
                        highest = new QuotaUse(percent, reset, guild);
                    }
                }
            }
            if (longest is not { } refusal)
                return new LimitCheck(null, highest);
            return new LimitCheck(
                new QueryOutcome(
                    StatusCodes.Status429TooManyRequests,
                    Problem: string.Format(
                        CultureInfo.InvariantCulture,
                        refusal.Guild ? GuildText : UserText,
                        Minutes(refusal.Wait)
                    ),
                    RetryAfter: refusal.Wait
                ),
                null
            );
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogNoLimits(logger, e, client.Guild);
            return Refuse(
                StatusCodes.Status503ServiceUnavailable,
                "The settings of your guild are not available. Ask again later."
            );
        }
    }

    /// <summary>The limit of a member in the guild: none for an administrator, else the override
    /// of the user, else the largest limit of the roles of the member, else none.</summary>
    private static long? MemberLimit(GuildSettings settings, MemberAccess member, ulong user)
    {
        if (member.IsAdministrator)
            return null;
        if (settings.Limits.Users.TryGetValue(user, out var own))
            return own;
        return member
            .RoleIds.Where(settings.Limits.Roles.ContainsKey)
            .Select(role => (long?)settings.Limits.Roles[role])
            .Max();
    }

    /// <summary>The wait until the use <paramref name="used"/> of <paramref name="uses"/> is
    /// below <paramref name="level"/>. The use falls when the oldest rows leave the
    /// window.</summary>
    private async Task<TimeSpan> WaitAsync(
        IQueryable<Use> uses,
        long used,
        double level,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        await foreach (
            var use in uses.OrderBy(u => u.At)
                .AsAsyncEnumerable()
                .WithCancellation(cancellationToken)
        )
        {
            used -= use.Tokens;
            if (used < level)
                return use.At + Window - now;
        }
        // Rows left the window after the sum.
        return TimeSpan.Zero;
    }

    /// <summary>The minutes of a wait for a text: at least one.</summary>
    internal static int Minutes(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));

    private static LimitCheck Refuse(int status, string problem) =>
        new(new QueryOutcome(status, Problem: problem), null);

    private sealed class Use
    {
        public DateTimeOffset At { get; init; }
        public long Tokens { get; init; }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The limits of a query in guild {GuildId} are not available"
    )]
    private static partial void LogNoLimits(ILogger logger, Exception e, ulong guildId);
}
