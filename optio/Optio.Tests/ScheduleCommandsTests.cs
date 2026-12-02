using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetCord.Services.ApplicationCommands;
using Optio.Discord;
using Optio.Schedules;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The schedule commands of the owner (<c>/optio schedules</c>) and of a moderator
/// (<c>/optiomod schedules</c>). Needs Docker for PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ScheduleCommandsTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;
    private const ulong Moderator = 400000000000000009;

    private readonly OptioFactory _factory = new(
        stream: true,
        database: true,
        settings: new() { ["Optio:MaxSchedulesPerUser"] = "30" }
    );

    private readonly FakeMessenger _discord = new();
    private readonly ScheduleReplies _replies;

    public ScheduleCommandsTests() =>
        _replies = new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new MessageTargets(_discord, NullLogger<MessageTargets>.Instance),
            _discord,
            NullLogger<ScheduleReplies>.Instance
        );

    public void Dispose() => _factory.Dispose();

    [Test]
    public async Task Owner_lists_views_and_cancels_only_the_own_schedules()
    {
        var own = await CreateAsync(Reader, "Bring shirts");
        var other = await CreateAsync(Owner, "Check the depots");

        var list = await _replies.OwnerListAsync(Guild, Reader, default);
        var view = await _replies.OwnerViewAsync(Guild, Reader, $" {own} ", default);
        var otherView = await _replies.OwnerViewAsync(Guild, Reader, other, default);
        var refused = await _replies.OwnerCancelAsync(Guild, Reader, other, default);
        var cancelled = await _replies.OwnerCancelAsync(Guild, Reader, own, default);
        var after = await _replies.OwnerViewAsync(Guild, Reader, own, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(list, Does.StartWith("Active schedules: 1.\n- `" + own + "` reminder, "));
            Assert.That(list, Does.EndWith(": Bring shirts"));
            Assert.That(list, Does.Not.Contain("Check the depots"));
            Assert.That(view, Does.StartWith($"Schedule `{own}`: reminder, active.\nText: Bring"));
            Assert.That(view, Does.Contain("\nRepeat: once. Time zone: UTC."));
            Assert.That(view, Does.Contain("\nTargets: Direct message to you"));
            Assert.That(view, Does.Not.Contain("Owner:"));
            Assert.That(otherView, Is.EqualTo("You have no schedule with this ID in this guild."));
            Assert.That(
                refused,
                Is.EqualTo("You have no active schedule with this ID in this guild.")
            );
            Assert.That(cancelled, Is.EqualTo($"Optio cancelled the schedule `{own}`."));
            Assert.That(after, Does.StartWith($"Schedule `{own}`: reminder, cancelled."));
            Assert.That(after, Does.Not.Contain("Next run"));
            Assert.That(_discord.Direct, Is.Empty);
        }
    }

    [Test]
    public async Task Moderator_lists_the_guild_or_one_member_and_views_with_the_owner()
    {
        var reader = await CreateAsync(Reader, "Bring shirts");
        await CreateAsync(Owner, "Check the depots");

        var all = await _replies.ModeratorListAsync(Guild, null, default);
        var one = await _replies.ModeratorListAsync(Guild, Owner, default);
        var view = await _replies.ModeratorViewAsync(Guild, reader, default);
        var unknown = await _replies.ModeratorViewAsync(Guild, "zzzzzzzz", default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Does.StartWith("Active schedules: 2."));
            Assert.That(all, Does.Contain($", <@{Reader}>: Bring shirts"));
            Assert.That(one, Does.StartWith("Active schedules: 1."));
            Assert.That(one, Does.Contain($", <@{Owner}>: Check the depots"));
            Assert.That(view, Does.Contain($"\nOwner: <@{Reader}>"));
            Assert.That(view, Does.Contain("\nTargets of the owner: Direct message to you"));
            Assert.That(unknown, Is.EqualTo("This guild has no schedule with this ID."));
        }
    }

    [Test]
    public async Task View_of_a_scheduled_query_shows_no_target_also_from_an_older_version()
    {
        var id = await CreateAsync(
            Reader,
            "Rifles?",
            [new(ScheduleTargetKind.Channel, ChannelId: FakeMessenger.General)],
            ScheduleKind.Query
        );

        var view = await _replies.OwnerViewAsync(Guild, Reader, id, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(view, Does.StartWith($"Schedule `{id}`: query, active."));
            Assert.That(view, Does.Not.Contain("Targets"));
        }
    }

    [TestCase("SHIRTS", "Bring shirts")]
    [TestCase("gener", "To the channel")]
    [TestCase("readers", "To the role")]
    [TestCase("ow", "To the stream")]
    public async Task Search_matches_the_text_and_the_names_of_the_targets(
        string text,
        string found
    )
    {
        await CreateAsync(Reader, "Bring shirts");
        await CreateAsync(
            Reader,
            "To the channel",
            [new(ScheduleTargetKind.Channel, ChannelId: FakeMessenger.General)]
        );
        await CreateAsync(
            Reader,
            "To the role",
            [
                new(
                    ScheduleTargetKind.Channel,
                    ChannelId: FakeMessenger.Staff,
                    RoleIds: [FakeMembers.ReadRole]
                ),
            ]
        );
        await CreateAsync(
            Reader,
            "To the stream",
            [new(ScheduleTargetKind.StreamUser, UserId: Owner)]
        );

        var result = await _replies.SearchAsync(Guild, $" {text} ", default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Does.StartWith("Active schedules: 1."));
            Assert.That(result, Does.EndWith(found));
        }
    }

    [Test]
    public async Task Moderator_cancel_tells_the_owner_the_reason_without_the_moderator()
    {
        var id = await CreateAsync(Reader, "Bring shirts");

        var cancelled = await _replies.ModeratorCancelAsync(
            Guild,
            "Atlas",
            id,
            " Spam ",
            Moderator,
            default
        );
        var again = await _replies.ModeratorCancelAsync(
            Guild,
            "Atlas",
            id,
            "Spam",
            Moderator,
            default
        );
        _discord.DirectFails = true;
        var second = await CreateAsync(Reader, "Check the depots");
        var noDirect = await _replies.ModeratorCancelAsync(
            Guild,
            "Atlas",
            second,
            "Spam",
            Moderator,
            default
        );

        var (user, content) = _discord.Direct.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                cancelled,
                Is.EqualTo($"Optio cancelled the schedule `{id}` of <@{Reader}>.")
            );
            Assert.That(user, Is.EqualTo(Reader));
            Assert.That(
                content,
                Is.EqualTo(
                    $"A moderator cancelled your schedule {id} in the guild Atlas: Bring shirts"
                        + "\nReason: Spam"
                )
            );
            Assert.That(content, Does.Not.Contain(Moderator.ToString()));
            Assert.That(again, Is.EqualTo("This guild has no active schedule with this ID."));
            Assert.That(
                noDirect,
                Does.EndWith("Optio could not send a direct message to the owner.")
            );
            Assert.That(
                await _replies.OwnerListAsync(Guild, Reader, default),
                Does.StartWith("You have no")
            );
        }
    }

    [Test]
    public async Task List_shows_the_first_20_schedules()
    {
        for (var i = 0; i < 21; i++)
            await CreateAsync(Reader, $"Schedule {i}");

        var list = await _replies.OwnerListAsync(Guild, Reader, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(list, Does.StartWith("Active schedules: 21."));
            Assert.That(list.Split('\n').Count(l => l.StartsWith("- ")), Is.EqualTo(20));
            Assert.That(
                list,
                Does.EndWith("The list shows the first 20. View a schedule for the full text.")
            );
        }
    }

    [Test]
    public async Task Without_the_query_Optio_has_no_schedules()
    {
        var reply = await ScheduleReplies.ReplyAsync(
            new ServiceCollection().BuildServiceProvider(),
            _ => Task.FromResult("x")
        );

        Assert.That(reply, Is.EqualTo("Optio has no schedules in this deployment."));
    }

    [Test]
    public void Owner_commands_are_list_view_and_cancel()
    {
        var group = typeof(MemberCommands.ScheduleCommands);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                group.GetCustomAttribute<SubSlashCommandAttribute>()!.Name,
                Is.EqualTo("schedules")
            );
            Assert.That(
                group
                    .GetMethods()
                    .Select(m => m.GetCustomAttribute<SubSlashCommandAttribute>()?.Name)
                    .OfType<string>(),
                Is.EquivalentTo(new[] { "list", "view", "cancel" })
            );
        }
    }

    /// <summary>Makes a schedule of <paramref name="user"/> tomorrow, a reminder by default, and
    /// gives its ID.</summary>
    private async Task<string> CreateAsync(
        ulong user,
        string text,
        IReadOnlyList<ScheduleTarget>? targets = null,
        ScheduleKind kind = ScheduleKind.Reminder
    )
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var (row, error) = await scope
            .ServiceProvider.GetRequiredService<ScheduleStore>()
            .CreateAsync(
                new NewSchedule(
                    Guild,
                    user,
                    kind,
                    text,
                    _factory.Time.GetUtcNow().AddDays(1),
                    ScheduleRepeat.None,
                    null,
                    "UTC",
                    targets
                ),
                default
            );
        Assert.That(row, Is.Not.Null, error);
        return row!.Id;
    }
}
