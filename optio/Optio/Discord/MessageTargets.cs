using System.Globalization;
using Optio.Streams;

namespace Optio.Discord;

/// <summary>A member in a guild that the bot holds: the guild, and the facts of the
/// member.</summary>
internal sealed record MemberInGuild(GuildView Guild, MemberFacts Member);

/// <summary>
/// The checks of the targets of a message (#141), for a tool call, for a new schedule, and for
/// each run. A message to a channel or a public thread needs the permission to send there for the
/// user and for the bot. A role mention, silent or not, needs a mentionable role or Mention
/// Everyone, for the user and for the bot. Each check gives null, or the cause of a refusal as a
/// text for the model and the user.
/// </summary>
internal sealed class MessageTargets(IDiscordMessenger discord, IMemberDirectory members)
{
    /// <summary>The longest text of a message of a user through Optio.</summary>
    public const int MaxText = 500;

    /// <summary>The guild and the user, or the cause when Optio cannot read them.</summary>
    public async Task<(MemberInGuild? Member, string? Error)> MemberAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        if (discord.Guild(guild) is not { } view)
            return (null, "Discord is not available for this guild now. Try later.");
        var access = await members.AccessAsync(guild, user, cancellationToken);
        return access.State switch
        {
            MemberState.Member => (new(view, new MemberFacts(user, access.RoleIds)), null),
            MemberState.NotMember => (null, "The user is not a member of this guild."),
            _ => (null, "Discord is not available for this guild now. Try later."),
        };
    }

    /// <summary>The channels and the public threads where the user and the bot can both
    /// send.</summary>
    public static IEnumerable<ChannelFacts> Writable(MemberInGuild member) =>
        member.Guild.Channels.Where(c =>
            ChannelPermissions.CanSend(member.Guild.Facts, member.Member, c)
            && ChannelPermissions.CanSend(member.Guild.Facts, member.Guild.Bot, c)
        );

    /// <summary>Null when the user and the bot can send to <paramref name="channelId"/> and
    /// mention each role of <paramref name="roleIds"/> there.</summary>
    public static string? CheckMessage(
        MemberInGuild member,
        ulong channelId,
        IReadOnlyCollection<ulong> roleIds
    )
    {
        var (guild, user) = member;
        if (guild.Channels.FirstOrDefault(c => c.Id == channelId) is not { } channel)
            return "The channel is not a text channel or a public thread of this guild.";
        if (!ChannelPermissions.CanSend(guild.Facts, user, channel))
            return $"The user cannot send messages in {channel.Name}.";
        if (!ChannelPermissions.CanSend(guild.Facts, guild.Bot, channel))
            return $"The bot of Optio cannot send messages in {channel.Name}.";
        foreach (var roleId in roleIds)
        {
            if (guild.Roles.FirstOrDefault(r => r.Id == roleId) is not { } role)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"The role {roleId} is not a role of this guild."
                );
            }
            if (!ChannelPermissions.CanMention(guild.Facts, user, channel, role))
                return $"The user cannot mention the role {role.Name}.";
            if (!ChannelPermissions.CanMention(guild.Facts, guild.Bot, channel, role))
                return $"The bot of Optio cannot mention the role {role.Name}.";
        }
        return null;
    }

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
}
