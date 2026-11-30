using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Optio.Storage;

/// <summary>A timeout of a member in Optio, from a moderator of the guild (#141).</summary>
public sealed class MemberTimeoutRow
{
    public required long GuildId { get; init; }

    public required long UserId { get; init; }

    /// <summary>The end of the timeout, or null: no end.</summary>
    public DateTimeOffset? EndsAt { get; init; }

    public string? Reason { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The Discord user ID of the moderator.</summary>
    public required long CreatedBy { get; init; }
}

/// <summary>
/// Reads and writes the timeouts of Optio. One timeout for each member, for each guild. A timeout
/// with an end in the past is not active, and a new timeout replaces it. Each change writes an
/// audit line.
/// </summary>
internal sealed partial class MemberTimeoutStore(
    OptioDbContext db,
    TimeProvider time,
    ILogger<MemberTimeoutStore> logger
)
{
    /// <summary>The longest reason of a timeout.</summary>
    public const int MaxReason = 500;

    /// <summary>Gives the member a timeout until <paramref name="endsAt"/>, or with no end. It
    /// replaces a timeout of the member.</summary>
    public async Task SetAsync(
        ulong guild,
        ulong user,
        DateTimeOffset? endsAt,
        string? reason,
        ulong moderator,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO member_timeouts (guild_id, user_id, ends_at, reason, created_at, created_by)
            VALUES ({(long)guild}, {(long)user}, {endsAt}, {reason}, {now}, {(long)moderator})
            ON CONFLICT (guild_id, user_id) DO UPDATE SET
              ends_at = excluded.ends_at, reason = excluded.reason,
              created_at = excluded.created_at, created_by = excluded.created_by
            """,
            cancellationToken
        );
        LogSet(
            logger,
            user,
            guild,
            endsAt?.ToString("u", CultureInfo.InvariantCulture) ?? "no end",
            moderator
        );
    }

    /// <summary>Removes the active timeout of the member. False when the member has
    /// none.</summary>
    public async Task<bool> RemoveAsync(
        ulong guild,
        ulong user,
        ulong moderator,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        var removed =
            await db
                .MemberTimeouts.Where(t =>
                    t.GuildId == (long)guild
                    && t.UserId == (long)user
                    && (t.EndsAt == null || t.EndsAt > now)
                )
                .ExecuteDeleteAsync(cancellationToken) == 1;
        if (removed)
            LogRemoved(logger, user, guild, moderator);
        return removed;
    }

    /// <summary>The active timeout of the member, or null.</summary>
    public Task<MemberTimeoutRow?> ActiveAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        return db
            .MemberTimeouts.AsNoTracking()
            .SingleOrDefaultAsync(
                t =>
                    t.GuildId == (long)guild
                    && t.UserId == (long)user
                    && (t.EndsAt == null || t.EndsAt > now),
                cancellationToken
            );
    }

    /// <summary>The active timeouts of the guild, the newest first.</summary>
    public Task<List<MemberTimeoutRow>> ListAsync(ulong guild, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return db
            .MemberTimeouts.AsNoTracking()
            .Where(t => t.GuildId == (long)guild && (t.EndsAt == null || t.EndsAt > now))
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: user {UserId} in guild {GuildId} got an Optio timeout until {End} from "
            + "moderator {ModeratorId}"
    )]
    private static partial void LogSet(
        ILogger logger,
        ulong userId,
        ulong guildId,
        string end,
        ulong moderatorId
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: the Optio timeout of user {UserId} in guild {GuildId} was removed by "
            + "moderator {ModeratorId}"
    )]
    private static partial void LogRemoved(
        ILogger logger,
        ulong userId,
        ulong guildId,
        ulong moderatorId
    );
}

/// <summary>
/// The timeout check of a member (#141): the timeout of Optio, and the timeout of Discord. A
/// member in a timeout cannot ask Optio, cannot make a schedule, and the schedules of the member
/// do not run. The query refuses such a member with <see cref="MemberTimeouts.ProblemType"/>.
/// </summary>
internal interface IMemberTimeouts
{
    /// <summary>Null when the member has no active timeout. Else the cause as a text for the
    /// member. <paramref name="discordUntil"/> is the end of the Discord timeout of the member,
    /// or null.</summary>
    Task<string?> RefusalAsync(
        ulong guild,
        ulong user,
        DateTimeOffset? discordUntil,
        CancellationToken cancellationToken
    );
}

/// <summary>The timeout check with the table <c>member_timeouts</c> and the end of the Discord
/// timeout.</summary>
internal sealed class MemberTimeouts(IServiceScopeFactory scopes, TimeProvider time)
    : IMemberTimeouts
{
    /// <summary>The problem type of a query of a member in a timeout (spec/06-query.md).</summary>
    public const string ProblemType = "urn:custos:problem:member-timeout";

    public async Task<string?> RefusalAsync(
        ulong guild,
        ulong user,
        DateTimeOffset? discordUntil,
        CancellationToken cancellationToken
    )
    {
        await using var scope = scopes.CreateAsyncScope();
        var timeout = await scope
            .ServiceProvider.GetRequiredService<MemberTimeoutStore>()
            .ActiveAsync(guild, user, cancellationToken);
        if (timeout is not null)
        {
            return timeout.EndsAt is { } end
                ? $"A moderator gave you a timeout in Optio until {Time(end)}."
                : "A moderator gave you a timeout in Optio with no end.";
        }
        return discordUntil is { } until && until > time.GetUtcNow()
            ? $"You have a timeout in Discord until {Time(until)}."
            : null;
    }

    private static string Time(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
