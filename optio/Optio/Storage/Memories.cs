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
/// queries. Each memory has an end: a fixed time, or a window that each read starts again. A
/// memory of a war ends with the war.</summary>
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

    /// <summary>The window of a sliding memory in seconds: each read sets the end to now plus the
    /// window. Null for a fixed end.</summary>
    public int? SlidingSeconds { get; set; }

    /// <summary>The war of the memory, from the War API. After this war, no one sees the memory,
    /// and the purge deletes it. Null for a memory of all wars.</summary>
    public Guid? WarId { get; set; }
}

/// <summary>The lifetime of a memory in seconds: a window that each read starts again, or with
/// <paramref name="Fixed"/>, a fixed end.</summary>
internal sealed record MemoryLifetime(int Seconds, bool Fixed = false)
{
    /// <summary>The shortest lifetime of a memory.</summary>
    public const int MinSeconds = 60;
}

/// <summary>A member, with the roles of now, who reads the memories of a guild.</summary>
internal sealed record MemoryReader(ulong Guild, ulong User, IReadOnlyCollection<ulong> RoleIds);

/// <summary>A memory that a member makes. With no lifetime, the memory slides with
/// <see cref="OptioOptions.MemorySlidingSeconds"/>. Without <paramref name="AllWars"/>, the
/// memory is of the current war.</summary>
internal sealed record NewMemory(
    ulong Guild,
    ulong User,
    MemoryScope Scope,
    ulong? Role,
    string Title,
    string Text,
    MemoryLifetime? Lifetime = null,
    bool AllWars = false
);

/// <summary>A change of a memory. A null member does not change. <paramref name="AllWars"/>
/// false makes the memory one of the current war.</summary>
internal sealed record MemoryChange(
    string? Title = null,
    string? Text = null,
    MemoryLifetime? Lifetime = null,
    bool? AllWars = null
);

/// <summary>
/// Reads and writes the memories. A memory after its end, or of an earlier war, is not visible,
/// and <see cref="StoragePurge"/> deletes it. With no known war, the memories of a war stay
/// visible. A member has at most <see cref="OptioOptions.MaxMemoriesPerUser"/> own memories in a
/// guild, and a guild at most <see cref="OptioOptions.MaxSharedMemories"/> memories of the guild
/// and of its roles. The store does not examine the privileges of the member. Each change writes
/// an audit line.
/// </summary>
internal sealed partial class MemoryStore(
    OptioDbContext db,
    ICurrentWar war,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<MemoryStore> logger
)
{
    public const int MaxTitle = 80;

    public const int MaxText = 500;

    private const string NoWar =
        "Optio does not know the current war. Try later, or keep the memory for all wars.";

    /// <summary>The memories that the reader sees: of the guild, of the roles of the reader, and
    /// of the reader. In this order, then by the role and the title.</summary>
    public async Task<List<MemoryRow>> VisibleAsync(
        MemoryReader reader,
        CancellationToken cancellationToken
    )
    {
        var current = await war.GetAsync(cancellationToken);
        var rows = await Visible(reader, current).AsNoTracking().ToListAsync(cancellationToken);
        return Ordered(rows);
    }

    private static List<MemoryRow> Ordered(IEnumerable<MemoryRow> rows) =>
        [
            .. rows.OrderBy(m => m.Scope)
                .ThenBy(m => m.RoleId)
                .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>The memories with the IDs that the reader sees. A read starts the window of a
    /// sliding memory again. It is not a change: it keeps the member of the last change.</summary>
    public async Task<List<MemoryRow>> ReadAsync(
        MemoryReader reader,
        IReadOnlyCollection<string> ids,
        CancellationToken cancellationToken
    )
    {
        var current = await war.GetAsync(cancellationToken);
        var now = time.GetUtcNow();
        var wanted = ids.ToArray();
        var rows = await Visible(reader, current)
            .Where(m => wanted.Contains(m.Id))
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (row.SlidingSeconds is { } seconds)
                row.ExpiresAt = now.AddSeconds(seconds);
        }
        await db.SaveChangesAsync(cancellationToken);
        return rows;
    }

    /// <summary>The visible memories of the guild, of all members or made by
    /// <paramref name="creator"/>, whose title or text holds <paramref name="text"/> when it is
    /// not null. Case does not matter. In the order of <see cref="VisibleAsync"/>.</summary>
    public async Task<List<MemoryRow>> ListAsync(
        ulong guild,
        ulong? creator,
        string? text,
        CancellationToken cancellationToken
    )
    {
        var current = await war.GetAsync(cancellationToken);
        var lower = text?.Trim().ToLowerInvariant();
        var rows = await Live(guild, current)
            .AsNoTracking()
            .Where(m =>
                (creator == null || m.CreatedBy == (long)creator)
                && (
                    lower == null
                    || m.Title.ToLower().Contains(lower)
                    || m.Text.ToLower().Contains(lower)
                )
            )
            .ToListAsync(cancellationToken);
        return Ordered(rows);
    }

    /// <summary>The visible memory with the ID in the guild, or null.</summary>
    public async Task<MemoryRow?> GetAsync(
        ulong guild,
        string id,
        CancellationToken cancellationToken
    )
    {
        var current = await war.GetAsync(cancellationToken);
        return await Live(guild, current)
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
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
        var lifetime = memory.Lifetime ?? new(o.MemorySlidingSeconds);
        if (Refusal(memory.Title, memory.Text, lifetime) is { } refusal)
            return (null, refusal);
        var current = await war.GetAsync(cancellationToken);
        if (!memory.AllWars && current is null)
            return (null, NoWar);

        var shared = memory.Scope != MemoryScope.User;
        var count = await Live(memory.Guild, current)
            .CountAsync(
                m =>
                    shared
                        ? m.Scope != MemoryScope.User
                        : m.Scope == MemoryScope.User && m.CreatedBy == (long)memory.User,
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
                ExpiresAt = now.AddSeconds(lifetime.Seconds),
                SlidingSeconds = lifetime.Fixed ? null : lifetime.Seconds,
                WarId = memory.AllWars ? null : current,
            },
            cancellationToken
        );
        LogChanged(logger, row.Id, memory.Guild, "saved", memory.User);
        return (row, null);
    }

    /// <summary>Changes a visible memory of the guild. <paramref name="actor"/> is the user who
    /// changes it. Gives the row, or the cause of a refusal as a text for the user.</summary>
    public async Task<(MemoryRow? Row, string? Error)> UpdateAsync(
        ulong guild,
        string id,
        MemoryChange change,
        ulong actor,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        if (Refusal(change.Title, change.Text, change.Lifetime) is { } refusal)
            return (null, refusal);
        var current = await war.GetAsync(cancellationToken);
        if (change.AllWars == false && current is null)
            return (null, NoWar);
        var row = await Live(guild, current)
            .SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (row is null)
            return (null, $"The guild has no memory with the ID {id}.");

        row.Title = change.Title?.Trim() ?? row.Title;
        row.Text = change.Text?.Trim() ?? row.Text;
        if (change.Lifetime is { } lifetime)
        {
            row.ExpiresAt = now.AddSeconds(lifetime.Seconds);
            row.SlidingSeconds = lifetime.Fixed ? null : lifetime.Seconds;
        }
        if (change.AllWars is { } allWars)
            row.WarId = allWars ? null : current;
        row.UpdatedBy = (long)actor;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        LogChanged(logger, id, guild, "changed", actor);
        return (row, null);
    }

    /// <summary>Deletes a visible memory of the guild. <paramref name="actor"/> is the user who
    /// deletes it. False when the guild has no such memory.</summary>
    public async Task<bool> DeleteAsync(
        ulong guild,
        string id,
        ulong actor,
        CancellationToken cancellationToken
    )
    {
        var current = await war.GetAsync(cancellationToken);
        var deleted =
            await Live(guild, current).Where(m => m.Id == id).ExecuteDeleteAsync(cancellationToken)
            == 1;
        if (deleted)
            LogChanged(logger, id, guild, "deleted", actor);
        return deleted;
    }

    /// <summary>The memories of the guild before their end, and not of a war before
    /// <paramref name="current"/>.</summary>
    private IQueryable<MemoryRow> Live(ulong guild, Guid? current)
    {
        var now = time.GetUtcNow();
        return db.Memories.Where(m =>
            m.GuildId == (long)guild
            && m.ExpiresAt > now
            && (current == null || m.WarId == null || m.WarId == current)
        );
    }

    private IQueryable<MemoryRow> Visible(MemoryReader reader, Guid? current)
    {
        var roles = reader.RoleIds.Select(r => (long)r).ToArray();
        return Live(reader.Guild, current)
            .Where(m =>
                m.Scope == MemoryScope.Guild
                || m.Scope == MemoryScope.Role && m.RoleId != null && roles.Contains(m.RoleId.Value)
                || m.Scope == MemoryScope.User && m.CreatedBy == (long)reader.User
            );
    }

    /// <summary>The cause of a refusal of the values, or null. A null value is no change, so it
    /// gives no refusal.</summary>
    private string? Refusal(string? title, string? text, MemoryLifetime? lifetime)
    {
        var o = options.Value;
        if (title?.Trim() is { } t && (t.Length is 0 or > MaxTitle || t.Contains('\n')))
            return $"The title of a memory is one line of 1 to {MaxTitle} characters.";
        if (text?.Trim().Length is 0 or > MaxText)
            return $"The text of a memory has 1 to {MaxText} characters.";
        return lifetime switch
        {
            null => null,
            { Seconds: < MemoryLifetime.MinSeconds } =>
                $"A memory lasts at least {MemoryLifetime.MinSeconds} seconds.",
            { Fixed: true, Seconds: var s } when s > o.MaxMemorySeconds =>
                $"A fixed memory lasts at most {o.MaxMemorySeconds} seconds.",
            { Fixed: false, Seconds: var s } when s > o.MaxMemorySlidingSeconds =>
                $"The window of a sliding memory is at most {o.MaxMemorySlidingSeconds} seconds.",
            _ => null,
        };
    }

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
