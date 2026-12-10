using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetCord.Services.ApplicationCommands;
using Optio.Discord;
using Optio.Queries;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The moderators, the timeouts of Optio and of Discord, and their checks. The tests with
/// a factory need Docker for PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ModerationTests
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong ModeratorRole = 500000000000000009;

    private static readonly GuildSettings Moderated = GuildSettings.Default with
    {
        Access = new() { ModeratorRoleIds = [ModeratorRole] },
    };

    [Test]
    public void Settings_keep_the_moderator_roles_once_and_at_most_25()
    {
        var kept = (
            GuildSettings.Default with
            {
                Access = new()
                {
                    QueryRoleIds = [FakeMembers.ReadRole],
                    ModeratorRoleIds = [ModeratorRole, ModeratorRole],
                },
            }
        ).Check();
        var many = (
            GuildSettings.Default with
            {
                Access = new()
                {
                    ModeratorRoleIds =
                    [
                        .. Enumerable.Range(1, 26).Select(i => ModeratorRole + (ulong)i),
                    ],
                },
            }
        ).Check();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                kept.Settings!.Access.ModeratorRoleIds,
                Is.EqualTo(new[] { ModeratorRole })
            );
            Assert.That(
                kept.Settings.Access.QueryRoleIds,
                Is.EqualTo(new[] { FakeMembers.ReadRole })
            );
            Assert.That(
                many.Refusal,
                Is.EqualTo("Access.ModeratorRoleIds has 26 entries. The limit is 25.")
            );
        }
    }

    [TestCase(true, false, false, true)]
    [TestCase(false, true, false, true)]
    [TestCase(false, false, true, false)]
    [TestCase(false, false, false, false)]
    public void Moderator_is_an_administrator_or_has_a_moderator_role(
        bool administrator,
        bool moderatorRole,
        bool queryRole,
        bool moderator
    )
    {
        ulong[] roles =
        [
            .. moderatorRole ? new[] { ModeratorRole } : [],
            .. queryRole ? new[] { FakeMembers.ReadRole } : [],
        ];

        Assert.That(
            MemberLimit.IsModerator(Moderated, new(MemberState.Member, roles, administrator)),
            Is.EqualTo(moderator)
        );
    }

    [TestCase(true, "Member", false, false, "Optio gives no timeout to a bot.")]
    [TestCase(false, "NotMember", false, false, "The user is not a member")]
    [TestCase(false, "Unavailable", false, false, "Discord did not answer.")]
    [TestCase(false, "Member", true, false, "Optio gives no timeout to an administrator")]
    [TestCase(false, "Member", false, true, "Optio gives no timeout to a moderator.")]
    [TestCase(false, "Member", false, false, null)]
    public void Moderator_gives_no_timeout_to_a_bot_an_administrator_or_a_moderator(
        bool bot,
        string state,
        bool administrator,
        bool moderator,
        string? refusal
    )
    {
        var target = new MemberAccess(
            Enum.Parse<MemberState>(state),
            moderator ? [ModeratorRole] : [],
            administrator
        );

        var cause = ModeratorCommands.TargetRefusal(bot, target, Moderated);

        Assert.That(cause, refusal is null ? Is.Null : Does.StartWith(refusal));
    }

    [Test]
    public void Each_moderator_command_needs_a_moderator()
    {
        var command = typeof(ModeratorCommands).GetCustomAttribute<SlashCommandAttribute>()!;
        var handlers = typeof(ModeratorCommands)
            .GetNestedTypes()
            .Append(typeof(ModeratorCommands))
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttribute<SubSlashCommandAttribute>() is not null)
            .ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.Name, Is.EqualTo("optiomod"));
            // A moderator is not always an administrator: Discord shows the command to each
            // member.
            Assert.That(command.DefaultGuildPermissions, Is.EqualTo(default(NetCord.Permissions)));
            Assert.That(
                handlers.Select(h => h.GetCustomAttribute<SubSlashCommandAttribute>()!.Name),
                Is.EquivalentTo(
                    new[]
                    {
                        "set",
                        "remove",
                        "list",
                        "list",
                        "search",
                        "view",
                        "cancel",
                        "list",
                        "search",
                        "view",
                        "delete",
                    }
                )
            );
            foreach (var handler in handlers)
            {
                Assert.That(
                    handler.GetCustomAttribute<RequireModeratorAttribute>(),
                    Is.Not.Null,
                    handler.Name
                );
            }
        }
    }

    [Test]
    public async Task Store_sets_replaces_lists_and_removes_a_timeout()
    {
        using var factory = Factory();
        var store = Store(factory, out var scope);
        await using var _ = scope;
        var now = factory.Time.GetUtcNow();

        await store.SetAsync(Guild, Reader, now.AddHours(1), "Spam", 1, default);
        var first = await store.ActiveAsync(Guild, Reader, default);
        await store.SetAsync(Guild, Reader, null, null, 2, default);
        var replaced = await store.ActiveAsync(Guild, Reader, default);
        await store.SetAsync(Guild, FakeMembers.Owner, now.AddMinutes(1), null, 1, default);
        var listed = await store.ListAsync(Guild, default);
        factory.Time.Advance(TimeSpan.FromMinutes(2));
        var afterEnd = await store.ListAsync(Guild, default);
        var removed = await store.RemoveAsync(Guild, Reader, 1, default);
        var again = await store.RemoveAsync(Guild, Reader, 1, default);
        var expired = await store.RemoveAsync(Guild, FakeMembers.Owner, 1, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first!.Reason, Is.EqualTo("Spam"));
            Assert.That(replaced!.EndsAt, Is.Null);
            Assert.That(replaced.CreatedBy, Is.EqualTo(2));
            Assert.That(
                listed.Select(t => (ulong)t.UserId),
                Is.EquivalentTo(new[] { Reader, FakeMembers.Owner })
            );
            Assert.That(afterEnd.Select(t => (ulong)t.UserId), Is.EqualTo(new[] { Reader }));
            Assert.That(removed, Is.True);
            Assert.That(again, Is.False);
            Assert.That(expired, Is.False);
            Assert.That(await store.ActiveAsync(Guild, Reader, default), Is.Null);
        }
    }

    [Test]
    public async Task Check_gives_the_cause_of_the_timeout_of_Optio_or_of_Discord()
    {
        using var factory = Factory();
        var timeouts = factory.Services.GetRequiredService<IMemberTimeouts>();
        var now = factory.Time.GetUtcNow();

        var none = await timeouts.RefusalAsync(Guild, Reader, now.AddMinutes(-1), default);
        var discord = await timeouts.RefusalAsync(Guild, Reader, now.AddMinutes(1), default);
        await SetAsync(factory, Reader, null);
        var optio = await timeouts.RefusalAsync(Guild, Reader, null, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(none, Is.Null);
            Assert.That(discord, Does.StartWith("You have a timeout in Discord until "));
            Assert.That(optio, Is.EqualTo("A moderator gave you a timeout in Optio with no end."));
        }
    }

    [Test]
    public async Task Query_of_a_member_in_a_timeout_gets_403_with_the_timeout_type()
    {
        using var factory = Factory();
        var limits = factory.Services.GetRequiredService<QueryLimits>();
        var client = new QueryClient("client", Guild, Reader);

        var before = await limits.CheckAsync(client, default);
        factory.Members.TimeOuts[(Guild, Reader)] = factory.Time.GetUtcNow().AddHours(1);
        var discord = await limits.CheckAsync(client, default);
        factory.Members.TimeOuts.Clear();
        await SetAsync(factory, Reader, factory.Time.GetUtcNow().AddHours(1));
        var optio = await limits.CheckAsync(client, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(before.Refusal, Is.Null);
            foreach (var refusal in new[] { discord.Refusal, optio.Refusal })
            {
                Assert.That(refusal!.Status, Is.EqualTo(StatusCodes.Status403Forbidden));
                Assert.That(refusal.Type, Is.EqualTo(MemberTimeouts.ProblemType));
            }
            Assert.That(discord.Refusal!.Problem, Does.Contain("in Discord"));
            Assert.That(optio.Refusal!.Problem, Does.Contain("in Optio"));
        }
    }

    private static OptioFactory Factory() => new(stream: true, query: true);

    private static MemberTimeoutStore Store(OptioFactory factory, out AsyncServiceScope scope)
    {
        scope = factory.Services.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<MemberTimeoutStore>();
    }

    /// <summary>Gives the user a timeout of Optio until <paramref name="end"/>.</summary>
    internal static async Task SetAsync(OptioFactory factory, ulong user, DateTimeOffset? end)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<MemberTimeoutStore>()
            .SetAsync(Guild, user, end, null, FakeMembers.Owner, default);
    }
}
