using NetCord;
using Optio.Discord;
using Optio.Streams;

namespace Optio.Tests;

public sealed class ChannelPermissionsTests
{
    private const ulong Guild = 1;
    private const ulong Owner = 2;
    private const ulong Member = 3;
    private const ulong Crew = 10;
    private const ulong Muted = 11;
    private const ulong Admins = 12;

    private static readonly GuildFacts Facts = new(
        Guild,
        Owner,
        new Dictionary<ulong, Permissions>
        {
            [Guild] = Permissions.ViewChannel | Permissions.SendMessages,
            [Crew] = Permissions.SendMessagesInThreads,
            [Muted] = 0,
            [Admins] = Permissions.Administrator,
        }
    );

    private static readonly RoleFacts Hidden = new(Crew, "Crew", Mentionable: false);
    private static readonly RoleFacts Open = new(Muted, "Muted", Mentionable: true);

    [Test]
    public void Member_sends_with_the_permissions_of_the_roles()
    {
        var channel = Channel();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ChannelPermissions.CanSend(Facts, Of(), channel), Is.True);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(), Thread()), Is.False);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Crew), Thread()), Is.True);
        }
    }

    [Test]
    public void Overwrites_apply_in_the_order_of_everyone_roles_and_member()
    {
        var everyoneDenied = Channel(new Overwrite(Guild, true, 0, Permissions.SendMessages));
        var roleAllows = Channel(
            new Overwrite(Guild, true, 0, Permissions.SendMessages),
            new Overwrite(Crew, true, Permissions.SendMessages, 0)
        );
        var roleDenies = Channel(
            new Overwrite(Crew, true, Permissions.SendMessages, 0),
            new Overwrite(Muted, true, 0, Permissions.SendMessages)
        );
        var memberAllows = Channel(
            new Overwrite(Muted, true, 0, Permissions.SendMessages),
            new Overwrite(Member, false, Permissions.SendMessages, 0)
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ChannelPermissions.CanSend(Facts, Of(), everyoneDenied), Is.False);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Crew), roleAllows), Is.True);
            // The allows of the roles come after the denies of the roles.
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Crew, Muted), roleDenies), Is.True);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Muted), roleDenies), Is.False);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Muted), memberAllows), Is.True);
        }
    }

    [Test]
    public void No_view_gives_no_send_and_the_owner_and_an_administrator_can_send()
    {
        var hidden = Channel(new Overwrite(Guild, true, 0, Permissions.ViewChannel));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ChannelPermissions.CanSend(Facts, Of(), hidden), Is.False);
            Assert.That(ChannelPermissions.CanSend(Facts, new(Owner, []), hidden), Is.True);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Admins), hidden), Is.True);
        }
    }

    [Test]
    public void Locked_thread_needs_manage_threads()
    {
        var locked = Thread() with { Locked = true };
        var managers = Thread(new Overwrite(Crew, true, Permissions.ManageThreads, 0)) with
        {
            Locked = true,
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Crew), locked), Is.False);
            Assert.That(ChannelPermissions.CanSend(Facts, Of(Crew), managers), Is.True);
        }
    }

    [Test]
    public void Mention_needs_a_mentionable_role_or_mention_everyone()
    {
        var mentions = Channel(new Overwrite(Crew, true, Permissions.MentionEveryone, 0));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ChannelPermissions.CanMention(Facts, Of(), Channel(), Open), Is.True);
            Assert.That(ChannelPermissions.CanMention(Facts, Of(), Channel(), Hidden), Is.False);
            Assert.That(ChannelPermissions.CanMention(Facts, Of(Crew), mentions, Hidden), Is.True);
            Assert.That(ChannelPermissions.CanNotifyGuild(Facts, Of(Crew)), Is.False);
            Assert.That(ChannelPermissions.CanNotifyGuild(Facts, Of(Admins)), Is.True);
        }
    }

    private static MemberFacts Of(params ulong[] roles) => new(Member, roles);

    private static ChannelFacts Channel(params Overwrite[] overwrites) =>
        new(100, "general", false, overwrites);

    private static ChannelFacts Thread(params Overwrite[] overwrites) =>
        new(101, "plans", true, overwrites);
}
