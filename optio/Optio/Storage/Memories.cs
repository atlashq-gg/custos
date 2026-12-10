using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Optio.Storage;

/// <summary>Who sees a memory.</summary>
public enum MemoryScope
{
    /// <summary>Each member of the guild who can ask Optio.</summary>
    Guild,

    /// <summary>Each member with the role of the memory.</summary>
    Role,

    /// <summary>Only the member who made it.</summary>
    User,
}

/// <summary>A memory of the agent in a guild (#270): a note that the model keeps for later
/// queries. Each memory has an end: a fixed time, or a window that each read starts
/// again.</summary>
public sealed class MemoryRow
{
    /// <summary>8 lowercase letters and digits, for example <c>k7m2q9xa</c>.</summary>
    public required string Id { get; init; }

    public required long GuildId { get; init; }

    public required MemoryScope Scope { get; init; }

    /// <summary>The role of a <see cref="MemoryScope.Role"/> memory.</summary>
    public long? RoleId { get; init; }

    public required string Title { get; set; }

    public required string Text { get; set; }

    /// <summary>The Discord user ID of the member who made the memory. The owner of a
    /// <see cref="MemoryScope.User"/> memory.</summary>
    public required long CreatedBy { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The Discord user ID of the last change.</summary>
    public required long UpdatedBy { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The end of the memory. After it, no one sees the memory, and the purge deletes
    /// it.</summary>
    public required DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The window of a sliding memory in days: each read sets the end to now plus the
    /// window. Null for a fixed end.</summary>
    public int? SlidingDays { get; set; }
}

/// <summary>The end of a memory: a fixed time, or a sliding window in days.</summary>
internal sealed record MemoryLifetime(DateTimeOffset? Expires, int? SlidingDays)
{
    public static MemoryLifetime Fixed(DateTimeOffset expires) => new(expires, null);

    public static MemoryLifetime Sliding(int days) => new(null, days);
}

/// <summary>A member, with the roles of now, who reads the memories of a guild.</summary>
internal sealed record MemoryReader(ulong Guild, ulong User, IReadOnlyCollection<ulong> RoleIds);

/// <summary>A memory that a member makes. With no lifetime, the memory slides with
/// <see cref="OptioOptions.MemorySlidingDays"/>.</summary>
internal sealed record NewMemory(
    ulong Guild,
    ulong User,
    MemoryScope Scope,
    ulong? Role,
    string Title,
    string Text,
    MemoryLifetime? Lifetime = null
);

/// <summary>A change of a memory. A null member does not change.</summary>
internal sealed record MemoryChange(
    string? Title = null,
    string? Text = null,
    MemoryLifetime? Lifetime = null
);

/// <summary>
/// Reads and writes the memories. A memory after its end is not visible, and
/// <see cref="StoragePurge"/> deletes it. A member has at most
/// <see cref="OptioOptions.MaxMemoriesPerUser"/> own memories in a guild, and a guild at most
/// <see cref="OptioOptions.MaxSharedMemories"/> memories of the guild and of its roles. The
/// store does not examine the privileges of the member. Each change writes an audit line.
/// </summary>
internal sealed partial class MemoryStore(
    OptioDbContext db,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<MemoryStore> logger
)
{
    public const int MaxTitle = 80;

    public const int MaxText = 500;

    /// <summary>The memories that the reader sees: of the guild, of the roles of the reader, and
    /// of the reader. In this order, then by the role and the title.</summary>
    public async Task<List<MemoryRow>> VisibleAsync(
        MemoryReader reader,
        CancellationToken cancellationToken
    )
    {
        var rows = await Visible(reader).AsNoTracking().ToListAsync(cancellationToken);
        return Ordered(rows);
    }

    private static List<MemoryRow> Ordered(IEnumerable<MemoryRow> rows) =>
        [
            .. rows.OrderBy(m => m.Scope)
                .ThenBy(m => m.RoleId)
                .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>The memories with the IDs that the reader sees. A read starts the window of a
    /// sliding memory again.</summary>
    public async Task<List<MemoryRow>> ReadAsync(
        MemoryReader reader,
        IReadOnlyCollection<string> ids,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        var wanted = ids.ToArray();
        var rows = await Visible(reader)
            .Where(m => wanted.Contains(m.Id))
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (row.SlidingDays is { } days)
                row.ExpiresAt = now.AddDays(days);
        }
        await db.SaveChangesAsync(cancellationToken);
        return rows;
    }

    /// <summary>The memories of the guild before their end, of all members or made by
    /// <paramref name="creator"/>, whose title or text holds <paramref name="text"/> when it is
    /// not null. Case does not matter. In the order of <see cref="VisibleAsync"/>.</summary>
    public async Task<List<MemoryRow>> ListAsync(
        ulong guild,
        ulong? creator,
        string? text,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        var lower = text?.Trim().ToLowerInvariant();
        var rows = await db
            .Memories.AsNoTracking()
            .Where(m =>
                m.GuildId == (long)guild
                && m.ExpiresAt > now
                && (creator == null || m.CreatedBy == (long)creator)
                && (
                    lower == null
                    || m.Title.ToLower().Contains(lower)
                    || m.Text.ToLower().Contains(lower)
                )
            )
            .ToListAsync(cancellationToken);
        return Ordered(rows);
    }

    /// <summary>The memory with the ID in the guild before its end, or null.</summary>
    public Task<MemoryRow?> GetAsync(ulong guild, string id, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return db
            .Memories.AsNoTracking()
            .SingleOrDefaultAsync(
                m => m.GuildId == (long)guild && m.Id == id && m.ExpiresAt > now,
                cancellationToken
            );
    }

    /// <summary>Makes a memory. Gives the row, or the cause of a refusal as a text for the
    /// user.</summary>
    public async Task<(MemoryRow? Row, string? Error)> SaveAsync(
        NewMemory memory,
        CancellationToken cancellationToken
    )
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        if ((memory.Scope == MemoryScope.Role) != memory.Role.HasValue)
            return (null, "A memory of a role needs the role, and only it has one.");
        var lifetime = memory.Lifetime ?? MemoryLifetime.Sliding(o.MemorySlidingDays);
        if (Refusal(memory.Title, memory.Text, lifetime, now) is { } refusal)
            return (null, refusal);

        var shared = memory.Scope != MemoryScope.User;
        var count = await db.Memories.CountAsync(
            m =>
                m.GuildId == (long)memory.Guild
                && m.ExpiresAt > now
                && (
                    shared
                        ? m.Scope != MemoryScope.User
                        : m.Scope == MemoryScope.User && m.CreatedBy == (long)memory.User
                ),
            cancellationToken
        );
        if (shared && count >= o.MaxSharedMemories)
        {
            return (
                null,
                $"The guild has {count} shared memories, the most that Optio permits. Delete "
                    + "one first."
            );
        }
        if (!shared && count >= o.MaxMemoriesPerUser)
        {
            return (
                null,
                $"The member has {count} memories in this guild, the most that Optio permits. "
                    + "Delete one first."
            );
        }

        var row = await RandomIds.AddAsync(
            db,
            id => new MemoryRow
            {
                Id = id,
                GuildId = (long)memory.Guild,
                Scope = memory.Scope,
                RoleId = (long?)memory.Role,
                Title = memory.Title.Trim(),
                Text = memory.Text.Trim(),
                CreatedBy = (long)memory.User,
                CreatedAt = now,
                UpdatedBy = (long)memory.User,
                UpdatedAt = now,
                ExpiresAt = End(lifetime, now),
                SlidingDays = lifetime.SlidingDays,
            },
            cancellationToken
        );
        LogChanged(logger, row.Id, memory.Guild, "saved", memory.User);
        return (row, null);
    }

    /// <summary>Changes a memory of the guild before its end. <paramref name="actor"/> is the
    /// user who changes it. Gives the row, or the cause of a refusal as a text for the
    /// user.</summary>
    public async Task<(MemoryRow? Row, string? Error)> UpdateAsync(
        ulong guild,
        string id,
        MemoryChange change,
        ulong actor,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        if (Refusal(change.Title, change.Text, change.Lifetime, now) is { } refusal)
            return (null, refusal);
        var row = await db.Memories.SingleOrDefaultAsync(
            m => m.GuildId == (long)guild && m.Id == id && m.ExpiresAt > now,
            cancellationToken
        );
        if (row is null)
            return (null, $"The guild has no memory with the ID {id}.");

        row.Title = change.Title?.Trim() ?? row.Title;
        row.Text = change.Text?.Trim() ?? row.Text;
        if (change.Lifetime is { } lifetime)
        {
            row.ExpiresAt = End(lifetime, now);
            row.SlidingDays = lifetime.SlidingDays;
        }
        row.UpdatedBy = (long)actor;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        LogChanged(logger, id, guild, "changed", actor);
        return (row, null);
    }

    /// <summary>Deletes a memory of the guild. <paramref name="actor"/> is the user who deletes
    /// it. False when the guild has no such memory.</summary>
    public async Task<bool> DeleteAsync(
        ulong guild,
        string id,
        ulong actor,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        var deleted =
            await db
                .Memories.Where(m => m.GuildId == (long)guild && m.Id == id && m.ExpiresAt > now)
                .ExecuteDeleteAsync(cancellationToken) == 1;
        if (deleted)
            LogChanged(logger, id, guild, "deleted", actor);
        return deleted;
    }

    private IQueryable<MemoryRow> Visible(MemoryReader reader)
    {
        var now = time.GetUtcNow();
        var roles = reader.RoleIds.Select(r => (long)r).ToArray();
        return db.Memories.Where(m =>
            m.GuildId == (long)reader.Guild
            && m.ExpiresAt > now
            && (
                m.Scope == MemoryScope.Guild
                || m.Scope == MemoryScope.Role && m.RoleId != null && roles.Contains(m.RoleId.Value)
                || m.Scope == MemoryScope.User && m.CreatedBy == (long)reader.User
            )
        );
    }

    /// <summary>The cause of a refusal of the values, or null. A null value is no change, so it
    /// gives no refusal.</summary>
    private string? Refusal(
        string? title,
        string? text,
        MemoryLifetime? lifetime,
        DateTimeOffset now
    )
    {
        var o = options.Value;
        if (title?.Trim() is { } t && (t.Length is 0 or > MaxTitle || t.Contains('\n')))
            return $"The title of a memory is one line of 1 to {MaxTitle} characters.";
        if (text?.Trim().Length is 0 or > MaxText)
            return $"The text of a memory has 1 to {MaxText} characters.";
        return lifetime switch
        {
            null => null,
            { Expires: { } expires, SlidingDays: null } when expires <= now =>
                "The end of a memory must be in the future.",
            { Expires: { } expires, SlidingDays: null }
                when expires > now.AddDays(o.MaxMemoryDays) =>
                $"The end of a memory is at most {o.MaxMemoryDays} days after now.",
            { Expires: not null, SlidingDays: null } => null,
            { Expires: null, SlidingDays: { } days }
                when days >= 1 && days <= o.MaxMemorySlidingDays => null,
            { Expires: null, SlidingDays: not null } =>
                $"The window of a sliding memory has 1 to {o.MaxMemorySlidingDays} days.",
            _ => "A memory has a fixed end or a sliding window, not both.",
        };
    }

    private static DateTimeOffset End(MemoryLifetime lifetime, DateTimeOffset now) =>
        lifetime.Expires ?? now.AddDays(lifetime.SlidingDays!.Value);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: the memory {Id} of guild {GuildId} was {Change} by user {UserId}"
    )]
    private static partial void LogChanged(
        ILogger logger,
        string id,
        ulong guildId,
        string change,
        ulong userId
    );
}
