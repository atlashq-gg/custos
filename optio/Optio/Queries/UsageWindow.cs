using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Storage;

namespace Optio.Queries;

/// <summary>The use of a limit in the window. <paramref name="Reset"/> is the time until the use
/// falls below the limit when it is at the limit, below the notice level when it is at the notice
/// level, else null.</summary>
internal sealed record LimitUse(long Used, long? Limit, TimeSpan? Reset)
{
    public int? Percent => Limit is { } limit ? (int)(Used * 100 / limit) : null;

    public bool IsFull => Used >= Limit;
}

/// <summary>Where the limit of a member comes from.</summary>
internal enum LimitSource
{
    None,
    Own,
    Role,
    Administrator,
}

/// <summary>The limit of a member in a guild, and its source. <paramref name="Role"/> is the role
/// of a limit from a role.</summary>
internal sealed record MemberLimit(long? Tokens, LimitSource Source, ulong Role = 0)
{
    /// <summary>True for an administrator, and for a member with a query role. A limit gives no
    /// access.</summary>
    public static bool CanAsk(GuildSettings settings, MemberAccess member) =>
        member.IsAdministrator || member.RoleIds.Any(settings.Access.QueryRoleIds.Contains);

    /// <summary>True for an administrator, and for a member with a moderator role.</summary>
    public static bool IsModerator(GuildSettings settings, MemberAccess member) =>
        member.IsAdministrator || member.RoleIds.Any(settings.Access.ModeratorRoleIds.Contains);

    /// <summary>True when the member can change a shared memory: an administrator, or a member
    /// with a memory role for a memory of the guild or of a role that the member has.</summary>
    public static bool CanChangeShared(
        GuildSettings settings,
        MemberAccess member,
        MemoryScope scope,
        ulong? role
    ) =>
        member.IsAdministrator
        || member.RoleIds.Any(settings.Access.MemoryRoleIds.Contains)
            && scope switch
            {
                MemoryScope.Guild => true,
                MemoryScope.Role => role is { } id && member.RoleIds.Contains(id),
                _ => false,
            };

    /// <summary>None for an administrator, else the limit of the user, else the largest limit of
    /// the roles of the member, else none.</summary>
    public static MemberLimit Of(GuildSettings settings, MemberAccess member, ulong user)
    {
        if (member.IsAdministrator)
            return new(null, LimitSource.Administrator);
        if (settings.Limits.Users.TryGetValue(user, out var own))
            return new(own, LimitSource.Own);
        return member
            .RoleIds.Where(settings.Limits.Roles.ContainsKey)
            .Select(role => new MemberLimit(settings.Limits.Roles[role], LimitSource.Role, role))
            .MaxBy(limit => limit.Tokens)
            ?? new(null, LimitSource.None);
    }
}

/// <summary>
/// The sliding hour of the limits. The use is the sum of the input, output, and cache write
/// tokens of the usage rows in the hour. Cache reads are free. The use falls when the oldest rows
/// leave the hour.
/// </summary>
internal sealed class UsageWindow(IOptions<OptioOptions> options, TimeProvider time)
{
    public static readonly TimeSpan Length = TimeSpan.FromHours(1);

    /// <summary>The usage rows in the hour.</summary>
    public IQueryable<QueryUsageRow> Rows(OptioDbContext db)
    {
        var since = time.GetUtcNow() - Length;
        return db.QueryUsage.AsNoTracking().Where(u => u.At > since);
    }

    /// <summary>The tokens of each row.</summary>
    public static IQueryable<Use> Tokens(IQueryable<QueryUsageRow> rows) =>
        rows.Select(u => new Use
        {
            At = u.At,
            Tokens = u.InputTokens + u.OutputTokens + u.CacheWriteTokens,
        });

    /// <summary>The use of <paramref name="rows"/> against <paramref name="limit"/>.</summary>
    public async Task<LimitUse> MeasureAsync(
        IQueryable<QueryUsageRow> rows,
        long? limit,
        CancellationToken cancellationToken
    )
    {
        var uses = Tokens(rows);
        var used = await uses.SumAsync(u => u.Tokens, cancellationToken);
        if (limit is not { } tokens)
            return new(used, null, null);
        var level = tokens * (options.Value.NoticePercent / 100.0);
        TimeSpan? reset =
            used >= tokens ? await TimeBelowAsync(uses, used, tokens, cancellationToken)
            : used >= level ? await TimeBelowAsync(uses, used, level, cancellationToken)
            : null;
        return new(used, tokens, reset);
    }

    /// <summary>The minutes of a wait for a text: at least one.</summary>
    public static int Minutes(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));

    /// <summary>The time until the use <paramref name="used"/> of <paramref name="uses"/> is below
    /// <paramref name="level"/>.</summary>
    private async Task<TimeSpan> TimeBelowAsync(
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
                return use.At + Length - now;
        }
        // Rows left the window after the sum.
        return TimeSpan.Zero;
    }

    /// <summary>The time and the tokens of one usage row.</summary>
    internal sealed class Use
    {
        public DateTimeOffset At { get; init; }
        public long Tokens { get; init; }
    }
}
