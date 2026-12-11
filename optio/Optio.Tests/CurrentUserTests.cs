using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Optio.Discord;
using Optio.Harness;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The facts of the user who asks (#337).</summary>
public sealed class CurrentUserTests
{
    private readonly CurrentUser _tool = new(
        new MessageTargets(new FakeMessenger(), NullLogger<MessageTargets>.Instance)
    );

    [Test]
    public async Task Member_gets_the_name_the_roles_and_the_guild()
    {
        var output = await CallAsync(FakeMembers.Reader);

        Assert.That(
            output.Content,
            Is.EqualTo(
                "{\"user_id\":\"400000000000000002\",\"display_name\":\"Rita\","
                    + "\"username\":\"user\","
                    + "\"roles\":[{\"role_id\":\"500000000000000001\",\"name\":\"Readers\"}],"
                    + "\"administrator\":false,\"guild_name\":\"Guild\"}"
            )
        );
    }

    [Test]
    public async Task Owner_is_an_administrator_and_has_the_username_as_the_display_name()
    {
        var output = await CallAsync(FakeMembers.Owner);

        using var json = JsonDocument.Parse(output.Content);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                json.RootElement.GetProperty("display_name").GetString(),
                Is.EqualTo("user")
            );
            Assert.That(json.RootElement.GetProperty("roles").GetArrayLength(), Is.Zero);
            Assert.That(json.RootElement.GetProperty("administrator").GetBoolean(), Is.True);
        }
    }

    [Test]
    public async Task User_who_is_not_a_member_gets_an_error()
    {
        var output = await CallAsync(7);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(output.IsError, Is.True);
            Assert.That(output.Content, Is.EqualTo("The user is not a member of this guild."));
        }
    }

    private Task<ToolOutput> CallAsync(ulong user) =>
        _tool.CallAsync(
            new ToolUser("token", FakeMembers.Guild, user),
            new Dictionary<string, JsonElement>(),
            default
        );
}
