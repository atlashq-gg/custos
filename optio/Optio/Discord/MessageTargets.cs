using System.Globalization;
using NetCord;

namespace Optio.Discord;

/// <summary>A member in a guild that the bot holds: the guild with the bot, and the
/// member.</summary>
internal sealed record MemberInGuild(GuildView Guild, PartialGuildUser Member);

/// <summary>
/// The checks of the targets of a message (#141), for a tool call, for a new schedule, and for
/// each run. A message to a channel or a public thread needs the permission to send there for the
/// user and for the bot. A role mention, silent or not, needs a mentionable role or Mention
/// Everyone, for the user and for the bot. Each check gives null, or the cause of a refusal as a
/// text for the model and the user.
/// </summary>
internal sealed partial class MessageTargets(
    IDiscordMessenger discord,
    ILogger<MessageTargets> logger
)
{
    /// <summary>The longest text of a message of a user through Optio.</summary>
    public const int MaxText = 500;

    /// <summary>How long a check waits for Discord.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private const string Unavailable = "Discord is not available for this guild now. Try later.";

    /// <summary>The guild and the user, or the cause when Optio cannot read them.</summary>
    public async Task<(MemberInGuild? Member, string? Error)> MemberAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        if (discord.Guild(guild) is not { } view)
            return (null, Unavailable);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            return await discord.MemberAsync(guild, user, timeout.Token) is { } member
                ? (new(view, member), null)
                : (null, "The user is not a member of this guild.");
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(logger, e, guild);
            return (null, Unavailable);
        }
    }

    /// <summary>The channels and the public threads where the user and the bot can both
    /// send.</summary>
    public static IEnumerable<IGuildChannel> Writable(MemberInGuild member) =>
        ChannelPermissions
            .Targets(member.Guild.Guild)
            .Where(c =>
                ChannelPermissions.CanSend(member.Guild.Guild, member.Member, c)
                && ChannelPermissions.CanSend(member.Guild.Guild, member.Guild.Bot, c)
            );

    /// <summary>Null when the user and the bot can send to <paramref name="channelId"/> and
    /// mention each role of <paramref name="roleIds"/> there.</summary>
    public static string? CheckMessage(
        MemberInGuild member,
        ulong channelId,
        IReadOnlyCollection<ulong> roleIds
    )
    {
        var ((guild, bot), user) = member;
        if (
            ChannelPermissions.Targets(guild).FirstOrDefault(c => c.Id == channelId)
            is not { } channel
        )
            return "The channel is not a text channel or a public thread of this guild.";
        var name = ChannelPermissions.Name(channel);
        if (!ChannelPermissions.CanSend(guild, user, channel))
            return $"The user cannot send messages in {name}.";
        if (!ChannelPermissions.CanSend(guild, bot, channel))
            return $"The bot of Optio cannot send messages in {name}.";
        foreach (var roleId in roleIds)
        {
            if (roleId == guild.Id || !guild.Roles.TryGetValue(roleId, out var role))
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"The role {roleId} is not a role of this guild."
                );
            }
            if (!ChannelPermissions.CanMention(guild, user, channel, role))
                return $"The user cannot mention the role {role.Name}.";
            if (!ChannelPermissions.CanMention(guild, bot, channel, role))
                return $"The bot of Optio cannot mention the role {role.Name}.";
        }
        return null;
    }

    /// <summary>
    /// Null when the member can send a stream message to <paramref name="target"/>, or to each
    /// member of the guild with no target. A message to another member needs only that the target
    /// is a member of the guild. A message to the guild needs Mention Everyone.
    /// </summary>
    public async Task<string?> CheckStreamAsync(
        MemberInGuild member,
        ulong? target,
        CancellationToken cancellationToken
    )
    {
        if (target is not { } user)
        {
            return ChannelPermissions.CanNotifyGuild(member.Guild.Guild, member.Member)
                ? null
                : "The user needs the permission Mention Everyone for a message to the guild.";
        }
        if (user == member.Member.Id)
            return null;
        var (other, error) = await MemberAsync(member.Guild.Guild.Id, user, cancellationToken);
        return other is not null ? null
            : error == Unavailable ? error
            : "The target is not a member of this guild.";
    }

    /// <summary>The text of a stream message: the label, and the text cut so that the message
    /// has at most <see cref="MaxText"/> characters (spec/05-stream.md).</summary>
    public static string StreamText(string label, string text) =>
        label.Length + text.Length <= MaxText
            ? label + text
            : label + text[..(MaxText - label.Length - 1)] + "…";

    /// <summary>The text of a message of <paramref name="user"/> to others: the name of the user
    /// as a mention that notifies nobody, the role mentions, and the text.</summary>
    public static string Content(
        string label,
        ulong user,
        IReadOnlyCollection<ulong> roleIds,
        string text
    )
    {
        var mentions = string.Concat(roleIds.Select(r => $"<@&{r}> "));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{label} from <@{user}>: {mentions}{text}"
        );
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The lookup of a member of guild {GuildId} for a message failed"
    )]
    private static partial void LogLookupFailed(ILogger logger, Exception exception, ulong guildId);
}
