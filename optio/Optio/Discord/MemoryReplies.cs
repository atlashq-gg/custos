using System.Globalization;
using System.Text;
using Optio.Queries;
using Optio.Storage;

namespace Optio.Discord;

/// <summary>
/// The replies of the Discord commands of the memories (#270): <c>/optio memories</c> for a
/// member, and <c>/optiomod memories</c> for a moderator. A member sees the own memories, and the
/// memories of the guild and of the own roles when the member can ask Optio. A member deletes a
/// memory that the member can change, with no question. A delete by a moderator sends the
/// creator a direct message with the title and the reason, without the name of the moderator.
/// </summary>
internal sealed partial class MemoryReplies(
    IServiceScopeFactory scopes,
    IDiscordMessenger discord,
    ILogger<MemoryReplies> logger
)
{
    /// <summary>The most memories in a list.</summary>
    public const int MaxListed = 20;

    private const string NotSeen = "You have no memory with this ID in this guild.";

    private const string NotInGuild = "This guild has no memory with this ID.";

    /// <summary>The reply of <paramref name="work"/>. Without the query, Optio has no
    /// memories.</summary>
    public static async Task<string> ReplyAsync(
        IServiceProvider services,
        Func<MemoryReplies, Task<string>> work
    ) =>
        services.GetService<MemoryReplies>() is { } replies
            ? await work(replies)
            : "Optio has no memories in this deployment.";

    /// <summary>The memories that the member sees.</summary>
    public async Task<string> OwnerListAsync(
        ulong guild,
        ulong user,
        MemberAccess member,
        CancellationToken cancellationToken
    ) =>
        List(
            (await VisibleAsync(guild, user, member, cancellationToken)).Rows,
            creators: false,
            "You see no memory in this guild."
        );

    /// <summary>A memory that the member sees, in full.</summary>
    public async Task<string> OwnerViewAsync(
        ulong guild,
        ulong user,
        MemberAccess member,
        string id,
        CancellationToken cancellationToken
    ) =>
        (await VisibleAsync(guild, user, member, cancellationToken)).Rows.FirstOrDefault(m =>
            m.Id == id.Trim()
        )
            is { } row
            ? View(row)
            : NotSeen;

    /// <summary>Deletes a memory that the member sees and can change, with no question: the
    /// command is an explicit action of the member.</summary>
    public async Task<string> OwnerDeleteAsync(
        ulong guild,
        ulong user,
        MemberAccess member,
        string id,
        CancellationToken cancellationToken
    )
    {
        id = id.Trim();
        var (rows, settings) = await VisibleAsync(guild, user, member, cancellationToken);
        if (rows.FirstOrDefault(m => m.Id == id) is not { } row)
            return NotSeen;
        if (
            row.Scope != MemoryScope.User
            && !MemberLimit.CanChangeShared(settings, member, row.Scope, (ulong?)row.RoleId)
        )
        {
            return "You cannot change this memory.";
        }
        return await WithStoresAsync(
            (memories, _) => memories.DeleteAsync(guild, id, user, cancellationToken)
        )
            ? $"Optio deleted the memory `{id}`."
            : NotSeen;
    }

    /// <summary>The memories of the guild, or the memories that one member made.</summary>
    public async Task<string> ModeratorListAsync(
        ulong guild,
        ulong? user,
        CancellationToken cancellationToken
    ) =>
        List(
            await WithStoresAsync(
                (memories, _) => memories.ListAsync(guild, user, null, cancellationToken)
            ),
            creators: true,
            "No memory matches."
        );

    /// <summary>The memories of the guild whose title or text holds <paramref name="text"/>.
    /// Case does not matter.</summary>
    public async Task<string> SearchAsync(
        ulong guild,
        string text,
        CancellationToken cancellationToken
    ) =>
        List(
            await WithStoresAsync(
                (memories, _) => memories.ListAsync(guild, null, text, cancellationToken)
            ),
            creators: true,
            "No memory matches."
        );

    /// <summary>A memory of the guild in full.</summary>
    public async Task<string> ModeratorViewAsync(
        ulong guild,
        string id,
        CancellationToken cancellationToken
    ) =>
        await WithStoresAsync(
            (memories, _) => memories.GetAsync(guild, id.Trim(), cancellationToken)
        )
            is { } row
            ? View(row)
            : NotInGuild;

    /// <summary>Deletes a memory of the guild, and sends its creator a direct message with the
    /// title and the reason.</summary>
    public async Task<string> ModeratorDeleteAsync(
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
        var (row, deleted) = await WithStoresAsync(
            async (memories, _) =>
            {
                var row = await memories.GetAsync(guild, id, cancellationToken);
                return (
                    row,
                    row is not null
                        && await memories.DeleteAsync(guild, id, moderator, cancellationToken)
                );
            }
        );
        if (!deleted)
            return NotInGuild;

        var creator = (ulong)row!.CreatedBy;
        var reply = $"Optio deleted the memory `{id}` of <@{creator}>.";
        try
        {
            await discord.DirectAsync(
                creator,
                MessageTargets.DiscordText(
                    $"A moderator deleted your memory {id} in the guild {guildName}: "
                        + $"{SettingsReplies.Line(row.Title)}\nReason: {reason}"
                ),
                cancellationToken
            );
            return reply;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogNoticeFailed(logger, e, id);
            return reply + " Optio could not send a direct message to the creator.";
        }
    }

    /// <summary>The memories that the member sees, and the settings of the guild. Only the own
    /// memories when the member cannot ask Optio.</summary>
    private Task<(List<MemoryRow> Rows, GuildSettings Settings)> VisibleAsync(
        ulong guild,
        ulong user,
        MemberAccess member,
        CancellationToken cancellationToken
    ) =>
        WithStoresAsync(
            async (memories, store) =>
            {
                var settings = await store.GetAsync(guild, cancellationToken);
                var rows = await memories.VisibleAsync(
                    new(guild, user, member.RoleIds),
                    cancellationToken
                );
                return (
                    MemberLimit.CanAsk(settings, member)
                        ? rows
                        : [.. rows.Where(m => m.Scope == MemoryScope.User)],
                    settings
                );
            }
        );

    /// <summary>The scope of a memory for a reply, with a mention of its role.</summary>
    private static string Scope(MemoryRow row) =>
        row.Scope switch
        {
            MemoryScope.Guild => "guild",
            MemoryScope.Role => $"role <@&{row.RoleId}>",
            _ => "own",
        };

    /// <summary>The war scope of a memory.</summary>
    private static string War(MemoryRow row) => row.WarId is null ? "all wars" : "this war";

    /// <summary>The end of a memory, and the window of a sliding memory.</summary>
    private static string End(MemoryRow row) =>
        row.SlidingSeconds is { } seconds
            ? $"{SettingsReplies.Time(row.ExpiresAt)} ({Duration(seconds)} after the last read)"
            : SettingsReplies.Time(row.ExpiresAt);

    /// <summary>A number of seconds as days, hours, minutes, and seconds, for example
    /// <c>1 day, 6 hours</c>.</summary>
    internal static string Duration(int seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        (int Value, string Unit)[] parts =
        [
            (span.Days, "day"),
            (span.Hours, "hour"),
            (span.Minutes, "minute"),
            (span.Seconds, "second"),
        ];
        return string.Join(
            ", ",
            parts
                .Where(p => p.Value > 0)
                .Select(p =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{p.Value} {p.Unit}{(p.Value == 1 ? "" : "s")}"
                    )
                )
        );
    }

    /// <summary>A memory in full, with its creator and its last change.</summary>
    private static string View(MemoryRow row) =>
        MessageTargets.DiscordText(
            new StringBuilder($"Memory `{row.Id}`: {Scope(row)}, {War(row)}.")
                .Append("\nTitle: ")
                .Append(row.Title)
                .Append("\nText: ")
                .Append(row.Text)
                .Append("\nEnd: ")
                .Append(End(row))
                .Append(
                    CultureInfo.InvariantCulture,
                    $"\nMade by <@{row.CreatedBy}> on {SettingsReplies.Time(row.CreatedAt)}."
                )
                .Append(
                    CultureInfo.InvariantCulture,
                    $" Last change by <@{row.UpdatedBy}> on {SettingsReplies.Time(row.UpdatedAt)}."
                )
                .ToString()
        );

    /// <summary>A list of memories, <see cref="MaxListed"/> at most.</summary>
    private static string List(IReadOnlyList<MemoryRow> rows, bool creators, string none)
    {
        if (rows.Count == 0)
            return none;
        var text = new StringBuilder(
            string.Create(CultureInfo.InvariantCulture, $"Memories: {rows.Count}.")
        );
        foreach (var row in rows.Take(MaxListed))
        {
            text.Append(
                    CultureInfo.InvariantCulture,
                    $"\n- `{row.Id}` {Scope(row)}, {War(row)}, ends "
                )
                .Append(SettingsReplies.Time(row.ExpiresAt));
            if (creators)
                text.Append(CultureInfo.InvariantCulture, $", <@{row.CreatedBy}>");
            text.Append(": ").Append(SettingsReplies.Line(row.Title));
        }
        if (rows.Count > MaxListed)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"\nThe list shows the first {MaxListed}. View a memory for the full text."
            );
        }
        return MessageTargets.DiscordText(text.ToString());
    }

    private async Task<T> WithStoresAsync<T>(Func<MemoryStore, GuildSettingsStore, Task<T>> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await work(
            scope.ServiceProvider.GetRequiredService<MemoryStore>(),
            scope.ServiceProvider.GetRequiredService<GuildSettingsStore>()
        );
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The creator of the memory {Id} did not get the notice of a delete"
    )]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string id);
}
