using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Optio.Discord;
using Optio.Events;
using Optio.Harness;
using Optio.Schedules;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The stream tool, the delivery of a run of a reminder, and the kind of a producer
/// event.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ReminderTests
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;

    private readonly FakeMessenger _discord = new();
    private readonly FakePublisher _stream = new();
    private readonly FakeTimeouts _timeouts = new();
    private readonly MessageTargets _targets;

    public ReminderTests() =>
        _targets = new MessageTargets(_discord, NullLogger<MessageTargets>.Instance);

    [Test]
    public async Task Stream_message_to_another_member_names_the_user()
    {
        var output = await Notify($$"""{"text":"Bring shirts","user_id":"{{Owner}}"}""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(output, Is.EqualTo(new ToolOutput("Sent.")));
            Assert.That(
                _stream.Published.Single(),
                Is.EqualTo((Guild, (ulong?)Owner, "Message from Rea: Bring shirts", (string?)null))
            );
        }
    }

    [Test]
    public async Task Stream_message_to_the_guild_needs_mention_everyone()
    {
        var reader = await Notify("""{"text":"Bring shirts","everyone":true}""");
        var owner = await Notify("""{"text":"Bring shirts","everyone":true}""", Owner);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.Content, Does.Contain("Mention Everyone"));
            Assert.That(_stream.Published.Single().User, Is.Null);
            Assert.That(owner.IsError, Is.False);
        }
    }

    [Test]
    public async Task Stream_message_with_no_target_goes_to_the_user_with_no_name()
    {
        await Notify("""{"text":"Bring shirts"}""");
        var stranger = await Notify("""{"text":"Hi","user_id":"7"}""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_stream.Published.Single().User, Is.EqualTo(Reader));
            Assert.That(_stream.Published.Single().Text, Is.EqualTo("Bring shirts"));
            Assert.That(stranger.Content, Is.EqualTo("The target is not a member of this guild."));
        }
    }

    [Test]
    public void Stream_text_is_cut_to_the_limit_of_the_stream()
    {
        var text = MessageTargets.StreamText("Message from Rea: ", new string('a', 500));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Has.Length.EqualTo(MessageTargets.MaxText));
            Assert.That(text, Does.StartWith("Message from Rea: aaa").And.EndWith("a…"));
        }
    }

    [Test]
    public async Task Reminder_with_no_target_is_a_direct_message_to_the_owner()
    {
        var outcome = await RunAsync([]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("ok"));
            Assert.That(_discord.Direct.Single(), Is.EqualTo((Reader, "Reminder: Bring shirts")));
        }
    }

    [Test]
    public async Task Reminder_goes_to_each_target_with_the_name_of_the_owner()
    {
        var outcome = await RunAsync([
            new(ScheduleTargetKind.Channel, FakeMessenger.General, [FakeMembers.ReadRole], true),
            new(ScheduleTargetKind.StreamUser, UserId: Owner),
            new(ScheduleTargetKind.StreamUser),
        ]);

        var sent = _discord.Sent.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("ok"));
            Assert.That(
                sent.Content,
                Is.EqualTo($"Reminder from <@{Reader}>: <@&{FakeMembers.ReadRole}> Bring shirts")
            );
            Assert.That(sent.Silent, Is.True);
            Assert.That(
                _stream.Published.Select(p => (p.User, p.Text, p.Reference)),
                Is.EqualTo(
                    new[]
                    {
                        (
                            (ulong?)Owner,
                            "Reminder from Rea: Bring shirts",
                            (string?)"schedule:k7m2q9xa"
                        ),
                        ((ulong?)Reader, "Reminder: Bring shirts", (string?)"schedule:k7m2q9xa"),
                    }
                )
            );
            Assert.That(_discord.Direct, Is.Empty);
        }
    }

    [Test]
    public async Task Target_that_the_permissions_refuse_now_gives_the_owner_a_direct_message()
    {
        var outcome = await RunAsync([
            new(ScheduleTargetKind.Channel, FakeMessenger.Staff),
            new(ScheduleTargetKind.StreamGuild),
            new(ScheduleTargetKind.StreamUser),
        ]);

        var notice = _discord.Direct.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("partial"));
            Assert.That(notice.User, Is.EqualTo(Reader));
            Assert.That(
                notice.Content,
                Does.StartWith("Optio could not deliver the reminder k7m2q9xa")
            );
            Assert.That(
                notice.Content,
                Does.Contain("#staff: The user cannot send messages in staff.")
            );
            Assert.That(notice.Content, Does.Contain("Stream of the guild: The user needs"));
            Assert.That(_stream.Published, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Reminder_of_a_member_in_a_timeout_sends_nothing()
    {
        _timeouts.Refusal = "A moderator gave you a timeout in Optio with no end.";

        var outcome = await RunAsync([new(ScheduleTargetKind.StreamUser, UserId: Reader)]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("timeout"));
            Assert.That(_stream.Published, Is.Empty);
            Assert.That(_discord.Direct, Is.Empty);
        }
    }

    [Test]
    public async Task Reminder_fails_when_each_target_fails()
    {
        _discord.DirectFails = true;

        Assert.That(await RunAsync([]), Is.EqualTo("failed"));
    }

    [TestCase(null, "event")]
    [TestCase("reminder", "reminder")]
    [TestCase("event", "event")]
    [TestCase("alert", "alert")]
    [TestCase("shout", null)]
    public void Producer_event_has_a_kind_that_Optio_knows(string? kind, string? read)
    {
        var message = kind is null ? """{"text":"x"}""" : $$"""{"text":"x","kind":"{{kind}}"}""";
        var body = Encoding.UTF8.GetBytes(
            $$$"""
            {"specversion":"1.0","id":"1","source":"optio","type":"reminder.sent",
            "time":"2026-11-29T12:00:00Z","data":{"policy":{"version":1,"guild":"1",
            "roles":["1"]},"message":{{{message}}}}}
            """
        );

        var parsed = ProducerEvent.Parse("events.optio.1.reminder.sent", 1, body);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsed?.Kind, Is.EqualTo(read));
            Assert.That(parsed?.Type, Is.EqualTo(read is null ? null : "reminder.sent"));
        }
    }

    private Task<ToolOutput> Notify(string arguments, ulong user = Reader) =>
        new StreamNotify(_targets, _discord, _stream).CallAsync(
            new ToolUser("token", Guild, user),
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!,
            default
        );

    private ScheduleRunner Runner() =>
        new(_targets, _discord, _stream, null!, _timeouts, NullLogger<ScheduleRunner>.Instance);

    private Task<string> RunAsync(ScheduleTarget[] targets) =>
        Runner().RunAsync(Run(targets), default);

    private static ScheduledRun Run(ScheduleTarget[] targets) =>
        new(
            "k7m2q9xa",
            Guild,
            Reader,
            ScheduleKind.Reminder,
            "Bring shirts",
            DateTimeOffset.UtcNow,
            targets,
            [],
            "UTC"
        );
}
