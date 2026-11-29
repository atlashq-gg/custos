using NetCord;
using NetCord.Gateway;

namespace Optio.Discord;

/// <summary>
/// The permissions of Discord for a message (#141). NetCord calculates the permissions of a member
/// in a channel from the roles and the overwrites. These rules add the targets of a message, the
/// rules of a public thread, and the rule of a mention.
/// </summary>
internal static class ChannelPermissions
{
    /// <summary>The targets of a message in the guild: the text channels, and the active public
    /// threads of a channel that the guild has.</summary>
    public static IEnumerable<IGuildChannel> Targets(Guild guild) =>
        guild
            .Channels.Values.Where(c => c is TextGuildChannel)
            .OrderBy(c => c.Position)
            .Concat(
                guild
                    .ActiveThreads.Values.OfType<PublicGuildThread>()
                    .Where(t => guild.Channels.ContainsKey(t.ParentId))
            );

    /// <summary>The name of a target.</summary>
    public static string Name(IGuildChannel channel) => ((INamedChannel)channel).Name;

    /// <summary>The permissions of the member in the channel. A thread has the permissions of its
    /// parent channel.</summary>
    public static Permissions Of(Guild guild, PartialGuildUser member, IGuildChannel channel) =>
        member.GetChannelPermissions(guild, channel is GuildThread t ? t.ParentId : channel.Id);

    /// <summary>True when the member can send a message to the channel or the public thread. A
    /// thread needs Send Messages in Threads, and a locked thread also Manage Threads.</summary>
    public static bool CanSend(Guild guild, PartialGuildUser member, IGuildChannel channel)
    {
        var permissions = Of(guild, member, channel);
        if (!permissions.HasFlag(Permissions.ViewChannel))
            return false;
        if (channel is not GuildThread thread)
            return permissions.HasFlag(Permissions.SendMessages);
        return permissions.HasFlag(Permissions.SendMessagesInThreads)
            && (!thread.Metadata.Locked || permissions.HasFlag(Permissions.ManageThreads));
    }

    /// <summary>True when the member can mention the role in the channel: the role is
    /// mentionable, or the member has Mention Everyone there. A silent mention has the same
    /// rule.</summary>
    public static bool CanMention(
        Guild guild,
        PartialGuildUser member,
        IGuildChannel channel,
        Role role
    ) => role.Mentionable || Of(guild, member, channel).HasFlag(Permissions.MentionEveryone);

    /// <summary>True when the member has Mention Everyone in the guild, for a stream message to
    /// the guild.</summary>
    public static bool CanNotifyGuild(Guild guild, PartialGuildUser member) =>
        member.GetPermissions(guild).HasFlag(Permissions.MentionEveryone);
}
