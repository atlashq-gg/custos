using NetCord;
using Optio.Discord;
using Optio.Tests.Infrastructure;
using static Optio.Tests.Infrastructure.DiscordModels;

namespace Optio.Tests;

/// <summary>The rules of a message on the permissions that NetCord calculates.</summary>
public sealed class ChannelPermissionsTests
{
    private const ulong GuildId = 1;
    private const ulong Owner = 2;
    private const ulong Member = 3;
    private const ulong Crew = 10;
    private const ulong Muted = 11;
    private const ulong Admins = 12;
    private const ulong Mentioners = 13;

    private const ulong General = 100;
    private const ulong Closed = 101;
    private const ulong Plans = 200;
    private const ulong Locked = 201;
    private const ulong Archive = 202;

    private static readonly NetCord.Gateway.Guild Guild = DiscordModels.Guild(
        GuildId,
        Owner,
        [
            Role(GuildId, "@everyone", Permissions.ViewChannel | Permissions.SendMessages),
            Role(Crew, "Crew", Permissions.SendMessagesInThreads, position: 1),
            Role(Muted, "Muted", 0, mentionable: true, position: 2),
            Role(Admins, "Admins", Permissions.Administrator, position: 3),
            Role(Mentioners, "Mentioners", Permissions.MentionEveryone, position: 4),
        ],
        [
            Text(General, "general"),
            Text(
                Closed,
                "closed",
                Overwrite(GuildId, true, 0, Permissions.SendMessages),
                Overwrite(Crew, true, Permissions.SendMessages),
                Overwrite(Muted, true, 0, Permissions.SendMessages | Permissions.ViewChannel)
            ),
        ],
        [
            Thread(Plans, "plans", General),
            Thread(Locked, "locked", General, locked: true),
            Thread(Archive, "archive", 999),
        ]
    );

    [Test]
    public void Targets_are_the_text_channels_and_the_public_threads_of_a_known_channel()
    {
        var names = ChannelPermissions.Targets(Guild).Select(ChannelPermissions.Name);

        Assert.That(names, Is.EquivalentTo(new[] { "general", "closed", "plans", "locked" }));
    }

    [Test]
    public void Member_sends_after_the_overwrites_of_the_channel()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CanSend(General), Is.True);
            Assert.That(CanSend(Closed), Is.False);
            Assert.That(CanSend(Closed, Crew), Is.True);
            Assert.That(CanSend(Closed, Muted), Is.False);
        }
    }

    [Test]
    public void Thread_needs_send_in_threads_and_a_locked_thread_needs_manage_threads()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CanSend(Plans), Is.False);
            Assert.That(CanSend(Plans, Crew), Is.True);
            Assert.That(CanSend(Locked, Crew), Is.False);
            Assert.That(CanSend(Locked, Admins), Is.True);
        }
    }

    [Test]
    public void Owner_and_administrator_can_send_everywhere()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                ChannelPermissions.CanSend(Guild, User(GuildId, Owner), Channel(Closed)),
                Is.True
            );
            Assert.That(CanSend(Closed, Admins), Is.True);
        }
    }

    [Test]
    public void Mention_needs_a_mentionable_role_or_mention_everyone()
    {
        var crew = Guild.Roles[Crew];
        var muted = Guild.Roles[Muted];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CanMention(muted), Is.True);
            Assert.That(CanMention(crew), Is.False);
            Assert.That(CanMention(crew, Mentioners), Is.True);
            Assert.That(ChannelPermissions.CanNotifyGuild(Guild, User(GuildId, Member)), Is.False);
            Assert.That(
                ChannelPermissions.CanNotifyGuild(Guild, User(GuildId, Member, Mentioners)),
                Is.True
            );
            Assert.That(
                ChannelPermissions.CanNotifyGuild(Guild, User(GuildId, Member, Admins)),
                Is.True
            );
            Assert.That(ChannelPermissions.CanNotifyGuild(Guild, User(GuildId, Owner)), Is.True);
        }
    }

    private static IGuildChannel Channel(ulong id) =>
        ChannelPermissions.Targets(Guild).Single(c => c.Id == id);

    private static bool CanSend(ulong channel, params ulong[] roles) =>
        ChannelPermissions.CanSend(Guild, User(GuildId, Member, roles), Channel(channel));

    private static bool CanMention(Role role, params ulong[] roles) =>
        ChannelPermissions.CanMention(Guild, User(GuildId, Member, roles), Channel(General), role);
}
