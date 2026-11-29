using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Optio.Discord;
using Optio.Harness;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class DiscordToolsTests
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong General = FakeMessenger.General;
    private const ulong Staff = FakeMessenger.Staff;
    private const ulong Muted = FakeMessenger.Muted;

    private static readonly ToolUser Reader = new("token", Guild, FakeMembers.Reader);

    private readonly FakeMessenger _discord = new();
    private readonly MessageTargets _targets;

    public DiscordToolsTests() =>
        _targets = new MessageTargets(_discord, NullLogger<MessageTargets>.Instance);

    [Test]
    public async Task List_channels_gives_the_channels_where_the_user_and_the_bot_can_send()
    {
        var output = await new DiscordTools.ListChannels(_targets).CallAsync(
            Reader,
            Args("{}"),
            default
        );

        Assert.That(
            output.Content,
            Is.EqualTo($$"""[{"channel_id":"{{General}}","name":"general","thread":false}]""")
        );
    }

    [Test]
    public async Task List_roles_tells_which_roles_the_user_can_mention()
    {
        var output = await new DiscordTools.ListRoles(_targets).CallAsync(
            Reader,
            Args("{}"),
            default
        );

        Assert.That(
            output.Content,
            Is.EqualTo(
                $$"""[{"role_id":"{{FakeMembers.ReadRole}}","name":"Readers","""
                    + "\"can_mention\":true},"
                    + $$"""{"role_id":"{{FakeMembers.OtherRole}}","name":"Officers","""
                    + "\"can_mention\":false}]"
            )
        );
    }

    [Test]
    public async Task Message_names_the_user_and_mentions_only_the_given_roles()
    {
        var output = await Send(
            $$"""{"channel_id":"{{General}}","text":"Bring shirts @everyone","""
                + $"\"role_ids\":[\"{FakeMembers.ReadRole}\"],\"silent\":true}}"
        );

        var sent = _discord.Sent.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(output, Is.EqualTo(new ToolOutput("Sent.")));
            Assert.That(sent.Channel, Is.EqualTo(General));
            Assert.That(
                sent.Content,
                Is.EqualTo(
                    $"Message from <@{FakeMembers.Reader}>: "
                        + $"<@&{FakeMembers.ReadRole}> Bring shirts @everyone"
                )
            );
            Assert.That(sent.Mentions, Is.EqualTo(new[] { FakeMembers.ReadRole }));
            Assert.That(sent.Silent, Is.True);
        }
    }

    [TestCase(Staff, "", "The user cannot send messages in staff.")]
    [TestCase(Muted, "", "The bot of Optio cannot send messages in muted.")]
    [TestCase(General, FakeMembers.OtherRole, "The user cannot mention the role Officers.")]
    [TestCase(General, 7, "The role 7 is not a role of this guild.")]
    [TestCase(42UL, "", "The channel is not a text channel or a public thread of this guild.")]
    public async Task Message_that_the_permissions_do_not_permit_is_not_sent(
        ulong channel,
        object role,
        string error
    )
    {
        var roles = role is "" ? "[]" : $"[\"{role}\"]";

        var output = await Send(
            $$"""{"channel_id":"{{channel}}","text":"Hi","role_ids":{{roles}}}"""
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(output, Is.EqualTo(new ToolOutput(error, IsError: true)));
            Assert.That(_discord.Sent, Is.Empty);
        }
    }

    [Test]
    public async Task Direct_message_goes_only_to_the_user_who_asks()
    {
        var tool = new DiscordTools.DirectMe(_discord);

        var output = await tool.CallAsync(Reader, Args("""{"text":"Bring shirts"}"""), default);
        var tooLong = await tool.CallAsync(
            Reader,
            Args($$"""{"text":"{{new string('a', 501)}}"}"""),
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(output, Is.EqualTo(new ToolOutput("Sent.")));
            Assert.That(_discord.Direct.Single(), Is.EqualTo((FakeMembers.Reader, "Bring shirts")));
            Assert.That(
                tool.Tool.Schema.GetProperty("properties").TryGetProperty("user_id", out _),
                Is.False
            );
            Assert.That(tooLong.IsError, Is.True);
        }
    }

    [Test]
    public async Task Find_member_gives_the_names_and_the_ids()
    {
        var output = await new DiscordTools.FindMember(_discord, _targets).CallAsync(
            Reader,
            Args("""{"name":"Ow"}"""),
            default
        );

        Assert.That(
            output.Content,
            Is.EqualTo($$"""[{"user_id":"{{FakeMembers.Owner}}","name":"Owen"}]""")
        );
    }

    [Test]
    public async Task Tools_need_the_bot_in_the_guild_and_the_user_in_the_guild()
    {
        var stranger = Reader with { User = 7 };
        var noBot = Reader with { Guild = FakeMembers.OtherGuild };

        var notMember = await new DiscordTools.ListChannels(_targets).CallAsync(
            stranger,
            Args("{}"),
            default
        );
        var unavailable = await new DiscordTools.ListChannels(_targets).CallAsync(
            noBot,
            Args("{}"),
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(notMember.Content, Is.EqualTo("The user is not a member of this guild."));
            Assert.That(unavailable.Content, Does.StartWith("Discord is not available"));
        }
    }

    private Task<ToolOutput> Send(string arguments) =>
        new DiscordTools.SendMessage(_discord, _targets).CallAsync(
            Reader,
            Args(arguments),
            default
        );

    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
}
