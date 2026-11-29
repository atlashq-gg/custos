using NetCord;
using Optio.Streams;

namespace Optio.Discord;

/// <summary>A permission overwrite of a channel: a role (or <c>@everyone</c>, with the ID of the
/// guild) or a member, with the permissions that it allows and denies.</summary>
internal sealed record Overwrite(ulong Id, bool IsRole, Permissions Allowed, Permissions Denied);

/// <summary>
/// A channel or a public thread that can hold a message. A thread has the overwrites of its
/// parent channel. <paramref name="Locked"/> is true for a locked thread.
/// </summary>
internal sealed record ChannelFacts(
    ulong Id,
    string Name,
    bool IsThread,
    IReadOnlyList<Overwrite> Overwrites,
    bool Locked = false
);

/// <summary>A role of a guild for a mention.</summary>
internal sealed record RoleFacts(ulong Id, string Name, bool Mentionable);

/// <summary>The permissions of Discord for a message (#141). They have no I/O.</summary>
internal static class ChannelPermissions
{
    /// <summary>The permissions of a member in a channel: the permissions of the roles, then the
    /// overwrites of <c>@everyone</c>, of the roles, and of the member, in the order of
    /// Discord. The owner and an administrator have each permission.</summary>
    public static Permissions Of(GuildFacts guild, MemberFacts member, ChannelFacts channel)
    {
        if (AccessPolicy.IsAdministrator(guild, member))
            return (Permissions)ulong.MaxValue;
        var permissions = member
            .RoleIds.Append(guild.GuildId)
            .Aggregate((Permissions)0, (all, role) => all | guild.Roles.GetValueOrDefault(role));

        if (channel.Overwrites.FirstOrDefault(o => o.IsRole && o.Id == guild.GuildId) is { } all)
            permissions = (permissions & ~all.Denied) | all.Allowed;
        var roles = channel
            .Overwrites.Where(o =>
                o.IsRole && o.Id != guild.GuildId && member.RoleIds.Contains(o.Id)
            )
            .ToList();
        permissions &= ~roles.Aggregate((Permissions)0, (d, o) => d | o.Denied);
        permissions |= roles.Aggregate((Permissions)0, (a, o) => a | o.Allowed);
        if (channel.Overwrites.FirstOrDefault(o => !o.IsRole && o.Id == member.UserId) is { } own)
            permissions = (permissions & ~own.Denied) | own.Allowed;
        return permissions;
    }

    /// <summary>True when the member can send a message in the channel or the public
    /// thread.</summary>
    public static bool CanSend(GuildFacts guild, MemberFacts member, ChannelFacts channel)
    {
        var permissions = Of(guild, member, channel);
        if (!permissions.HasFlag(Permissions.ViewChannel))
            return false;
        if (!channel.IsThread)
            return permissions.HasFlag(Permissions.SendMessages);
        return permissions.HasFlag(Permissions.SendMessagesInThreads)
            && (!channel.Locked || permissions.HasFlag(Permissions.ManageThreads));
    }

    /// <summary>True when the member can mention the role in the channel: the role is
    /// mentionable, or the member has Mention Everyone. A silent mention has the same
    /// rule.</summary>
    public static bool CanMention(
        GuildFacts guild,
        MemberFacts member,
        ChannelFacts channel,
        RoleFacts role
    ) => role.Mentionable || Of(guild, member, channel).HasFlag(Permissions.MentionEveryone);

    /// <summary>True when the member has Mention Everyone in the guild, for a stream message to
    /// the guild.</summary>
    public static bool CanNotifyGuild(GuildFacts guild, MemberFacts member) =>
        AccessPolicy.IsAdministrator(guild, member)
        || member
            .RoleIds.Append(guild.GuildId)
            .Any(role =>
                guild.Roles.TryGetValue(role, out var permissions)
                && permissions.HasFlag(Permissions.MentionEveryone)
            );
}
