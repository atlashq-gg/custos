using System.Globalization;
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
                + $"Resets in {UsageWindow.Minutes(Reset)} min."
        );
}

/// <summary>
/// The access and the token limits of a query: the query roles of the guild, the limit of the
/// member, the cap of the user in all guilds, and the pool of the guild, each in the sliding hour
/// of <see cref="UsageWindow"/>. Optio knows the tokens of a query only after the model answers,
/// so it admits a query while the use is below each limit, and one query can go over a limit.
/// </summary>
internal sealed partial class QueryLimits(
    IMemberDirectory members,
    IServiceScopeFactory scopes,
    UsageWindow window,
    ILogger<QueryLimits> logger
)
{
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
            if (!MemberLimit.CanAsk(settings, member))
            {
                return Refuse(
                    StatusCodes.Status403Forbidden,
                    "You have no role that may ask Optio in this guild."
                );
            }

            var operatorLimits = await services
                .GetRequiredService<OperatorLimitStore>()
                .GetAsync(client.Guild, client.User, cancellationToken);
            var rows = window.Rows(services.GetRequiredService<OptioDbContext>());
            (long? Limit, IQueryable<QueryUsageRow> Rows, bool Guild)[] limits =
            [
                (
                    MemberLimit.Of(settings, member, client.User).Tokens,
                    rows.Where(u =>
                        u.GuildId == (long)client.Guild && u.UserId == (long)client.User
                    ),
                    false
                ),
                (operatorLimits.UserCap, rows.Where(u => u.UserId == (long)client.User), false),
                (operatorLimits.GuildPool, rows.Where(u => u.GuildId == (long)client.Guild), true),
            ];

            (TimeSpan Wait, bool Guild)? longest = null;
            QuotaUse? highest = null;
            foreach (var (limit, limitRows, guild) in limits)
            {
                if (limit is null)
                    continue;
                var use = await window.MeasureAsync(limitRows, limit, cancellationToken);
                if (use.Reset is not { } reset)
                    continue;
                if (use.IsFull)
                {
                    if (longest is null || reset > longest.Value.Wait)
                        longest = (reset, guild);
                }
                else if (highest is null || use.Percent > highest.Percent)
                {
                    highest = new QuotaUse(use.Percent!.Value, reset, guild);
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
                        UsageWindow.Minutes(refusal.Wait)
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

    private static LimitCheck Refuse(int status, string problem) =>
        new(new QueryOutcome(status, Problem: problem), null);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The limits of a query in guild {GuildId} are not available"
    )]
    private static partial void LogNoLimits(ILogger logger, Exception e, ulong guildId);
}
