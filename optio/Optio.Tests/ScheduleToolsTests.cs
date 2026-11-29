using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Optio.Discord;
using Optio.Harness;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The tools that make, list, and cancel the reminders of a user. Needs Docker for
/// PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ScheduleToolsTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;

    // The stream gives the factory its fake clock and no hosted service but the migrator.
    private readonly OptioFactory _factory = new(
        stream: true,
        database: true,
        settings: new() { ["Optio:MaxSchedulesPerUser"] = "2" }
    );

    // The fake clock cannot go back, so the start is after the real time.
    private readonly DateTimeOffset _now = new(
        DateTime.UtcNow.Date.AddDays(2).AddHours(8),
        TimeSpan.Zero
    );

    private readonly FakeMessenger _discord = new();
    private readonly ScheduleTools.Create _create;
    private readonly ScheduleTools.List _list;
    private readonly ScheduleTools.Cancel _cancel;

    public ScheduleToolsTests()
    {
        _factory.Time.SetUtcNow(_now);
        var targets = new MessageTargets(_discord, NullLogger<MessageTargets>.Instance);
        var scopes = _factory.Services.GetRequiredService<IServiceScopeFactory>();
        _create = new(scopes, targets);
        _list = new(scopes, targets);
        _cancel = new(scopes);
    }

    public void Dispose() => _factory.Dispose();

    /// <summary>The local time of tomorrow at 09:00 as the tools take it.</summary>
    private string Tomorrow =>
        _now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T09:00";

    [Test]
    public async Task Reminder_keeps_each_target_with_its_fixed_arguments()
    {
        var output = await CreateAsync(
            $$"""
            {
              "text": "Bring shirts",
              "first_run": "{{Tomorrow}}",
              "time_zone": "Europe/Oslo",
              "repeat": "daily",
              "targets": [
                { "kind": "direct" },
                {
                  "kind": "channel",
                  "channel_id": "{{FakeMessenger.General}}",
                  "role_ids": ["{{FakeMembers.ReadRole}}", "{{FakeMembers.ReadRole}}"],
                  "silent": true
                },
                { "kind": "stream", "user_id": "{{Reader}}" },
                { "kind": "stream" },
                { "kind": "stream", "everyone": true },
                { "kind": "direct" }
              ]
            }
            """,
            Owner
        );

        Assert.That(output.IsError, Is.False, output.Content);
        using var result = JsonDocument.Parse(output.Content);
        var id = result.RootElement.GetProperty("schedule_id").GetString()!;
        var row = await RowAsync(id);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                result
                    .RootElement.GetProperty("targets")
                    .EnumerateArray()
                    .Select(t => t.GetString()),
                Is.EqualTo(
                    new[]
                    {
                        "Direct message to you",
                        "#general, @Readers, silent",
                        "Stream of Rea",
                        "Your stream",
                        "Stream of the guild",
                    }
                )
            );
            Assert.That(result.RootElement.GetProperty("repeat").GetString(), Is.EqualTo("daily"));
            Assert.That(
                result.RootElement.GetProperty("next_run_local").GetString(),
                Does.EndWith("T09:00:00+01:00")
            );
            Assert.That(row.Kind, Is.EqualTo(ScheduleKind.Reminder));
            Assert.That(row.TimeZone, Is.EqualTo("Europe/Oslo"));
            Assert.That(row.TargetList()[1].Kind, Is.EqualTo(ScheduleTargetKind.Channel));
            Assert.That(row.TargetList()[1].ChannelId, Is.EqualTo(FakeMessenger.General));
            Assert.That(row.TargetList()[1].Silent, Is.True);
            Assert.That(row.TargetList()[1].RoleIds, Is.EqualTo(new[] { FakeMembers.ReadRole }));
            Assert.That(row.TargetList()[3].UserId, Is.EqualTo(Owner));
        }
    }

    [Test]
    public async Task Zone_is_the_zone_of_the_request_else_UTC()
    {
        var oslo = await CreateAsync(
            $$"""{"text":"Shirts","first_run":"{{Tomorrow}}"}""",
            timeZone: "Europe/Oslo"
        );
        var unknown = await CreateAsync(
            $$"""{"text":"Shirts","first_run":"{{Tomorrow}}"}""",
            timeZone: "Mars/Olympus"
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Member(oslo, "time_zone"), Is.EqualTo("Europe/Oslo"));
            Assert.That(Member(unknown, "time_zone"), Is.EqualTo("UTC"));
            Assert.That(Member(unknown, "next_run"), Does.EndWith("T09:00:00Z"));
        }
    }

    [TestCase("""{"text":"","first_run":"T"}""", "The text of a reminder has 1 to 500")]
    [TestCase("""{"text":"x","first_run":"T","time_zone":"Mars/Olympus"}""", "Mars/Olympus")]
    [TestCase("""{"text":"x","first_run":"TZ"}""", "with no offset")]
    [TestCase("""{"text":"x","first_run":"2020-01-01T09:00"}""", "must be in the future")]
    [TestCase("""{"text":"x","first_run":"T","repeat":"monthly"}""", "none, daily, weekly")]
    [TestCase("""{"text":"x","first_run":"T","targets":[{"kind":"dm"}]}""", "direct, channel")]
    [TestCase(
        """{"text":"x","first_run":"T","targets":[{"kind":"channel","channel_id":"STAFF"}]}""",
        "The user cannot send messages in staff."
    )]
    [TestCase(
        """{"text":"x","first_run":"T","targets":[{"kind":"channel","channel_id":"GEN","""
            + """ "role_ids":["OFF"]}]}""",
        "The user cannot mention the role Officers."
    )]
    [TestCase(
        """{"text":"x","first_run":"T","targets":[{"kind":"stream","everyone":true}]}""",
        "Mention Everyone"
    )]
    [TestCase(
        """{"text":"x","first_run":"T","targets":[{"kind":"stream","user_id":"1"}]}""",
        "The target is not a member of this guild."
    )]
    public async Task Reminder_that_a_rule_or_a_permission_refuses_is_a_tool_error(
        string arguments,
        string error
    )
    {
        var output = await CreateAsync(
            arguments
                .Replace("\"T", $"\"{Tomorrow}")
                .Replace("STAFF", $"{FakeMessenger.Staff}")
                .Replace("GEN", $"{FakeMessenger.General}")
                .Replace("OFF", $"{FakeMembers.OtherRole}")
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(output.IsError, Is.True);
            Assert.That(output.Content, Does.Contain(error));
            Assert.That(await ListAsync(Reader), Is.Empty);
        }
    }

    [Test]
    public async Task More_targets_or_schedules_than_the_limits_are_refused()
    {
        var six = await CreateAsync(
            $$"""
            {"text":"x","first_run":"{{Tomorrow}}","targets":[
              {"kind":"direct"},{"kind":"stream"},{"kind":"stream","everyone":true},
              {"kind":"stream","user_id":"{{Reader}}"},
              {"kind":"channel","channel_id":"{{FakeMessenger.General}}"},
              {"kind":"channel","channel_id":"{{FakeMessenger.General}}","silent":true}
            ]}
            """,
            Owner
        );
        await CreateAsync($$"""{"text":"One","first_run":"{{Tomorrow}}"}""");
        await CreateAsync($$"""{"text":"Two","first_run":"{{Tomorrow}}"}""");
        var third = await CreateAsync($$"""{"text":"Three","first_run":"{{Tomorrow}}"}""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(six.Content, Is.EqualTo("A reminder has 5 targets at most."));
            Assert.That(third.Content, Does.StartWith("The member has 2 active schedules"));
        }
    }

    [Test]
    public async Task Question_shows_the_time_in_the_zone_of_the_user_and_each_target()
    {
        var shown = await _create.ShownAsync(
            User(Reader, "Europe/Oslo"),
            Arguments(
                $$"""
                {
                  "text": "Bring shirts",
                  "first_run": "{{Tomorrow}}",
                  "time_zone": "UTC",
                  "repeat": "hours",
                  "repeat_hours": 6,
                  "targets": [{ "kind": "stream", "user_id": "{{Owner}}" }]
                }
                """
            ),
            default
        );
        var refused = await _create.ShownAsync(
            User(Reader),
            Arguments("""{"text":"x","first_run":"tomorrow"}"""),
            default
        );
        var noTarget = await _create.ShownAsync(
            User(Reader),
            Arguments($$"""{"text":"x","first_run":"{{Tomorrow}}"}"""),
            default
        );

        // A first run at 09:00 UTC shows in the zone of the user, with no zone name.
        var local = TimeZoneInfo
            .ConvertTime(
                _now.Date.AddDays(1).AddHours(9),
                TimeZoneInfo.Utc,
                TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo")
            )
            .ToString("ddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                shown,
                Is.EqualTo(new[] { "Bring shirts", local, "each 6 hours", "Stream of Owen" })
            );
            Assert.That(refused, Is.Null);
            Assert.That(noTarget![^1], Is.EqualTo("Direct message to you"));
        }
    }

    [Test]
    public async Task User_lists_and_cancels_only_the_own_schedules()
    {
        var own = Member(
            await CreateAsync($$"""{"text":"Mine","first_run":"{{Tomorrow}}"}"""),
            "schedule_id"
        );
        var other = Member(
            await CreateAsync($$"""{"text":"Other","first_run":"{{Tomorrow}}"}""", Owner),
            "schedule_id"
        );

        var listed = await ListAsync(Reader);
        var shownOwn = await _cancel.ShownAsync(User(Reader), Id(own), default);
        var shownOther = await _cancel.ShownAsync(User(Reader), Id(other), default);
        var refused = await _cancel.CallAsync(User(Reader), Id(other), default);
        var cancelled = await _cancel.CallAsync(User(Reader), Id(own), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                listed.Select(s => s.GetProperty("text").GetString()),
                Is.EqualTo(new[] { "Mine" })
            );
            Assert.That(
                listed.Single().GetProperty("targets")[0].GetString(),
                Is.EqualTo("Direct message to you")
            );
            Assert.That(shownOwn, Is.EqualTo(new[] { "Mine" }));
            Assert.That(shownOther, Is.Null);
            Assert.That(refused.IsError, Is.True);
            Assert.That(cancelled, Is.EqualTo(new ToolOutput("Cancelled.")));
            Assert.That(await ListAsync(Reader), Is.Empty);
            Assert.That(await ListAsync(Owner), Has.Count.EqualTo(1));
        }
    }

    private static ToolUser User(ulong user, string? timeZone = null) =>
        new("token", Guild, user, timeZone);

    private static Dictionary<string, JsonElement> Arguments(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static Dictionary<string, JsonElement> Id(string id) =>
        Arguments($$"""{"schedule_id":"{{id}}"}""");

    private static string Member(ToolOutput output, string name)
    {
        Assert.That(output.IsError, Is.False, output.Content);
        using var document = JsonDocument.Parse(output.Content);
        return document.RootElement.GetProperty(name).GetString()!;
    }

    private Task<ToolOutput> CreateAsync(
        string arguments,
        ulong user = Reader,
        string? timeZone = null
    ) => _create.CallAsync(User(user, timeZone), Arguments(arguments), default);

    private async Task<List<JsonElement>> ListAsync(ulong user)
    {
        var output = await _list.CallAsync(User(user), Arguments("{}"), default);
        return [.. JsonDocument.Parse(output.Content).RootElement.EnumerateArray()];
    }

    private async Task<ScheduleRow> RowAsync(string id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return (
            await scope
                .ServiceProvider.GetRequiredService<ScheduleStore>()
                .GetAsync(Guild, id, default)
        )!;
    }
}
