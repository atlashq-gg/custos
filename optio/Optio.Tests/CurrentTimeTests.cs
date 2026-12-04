using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Optio.Harness;

namespace Optio.Tests;

public sealed class CurrentTimeTests
{
    private const string UtcOnly =
        """{"utc":"2026-11-29T14:03:05Z","utc_weekday":"Sunday","note":"The time zone of the """
        + """user is not known. Each text is in UTC.","text":"2026-11-29 14:03 UTC"}""";

    private readonly CurrentTime _tool = new(
        new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 14, 3, 5, 789, TimeSpan.Zero))
    );

    [Test]
    public async Task Without_a_zone_gives_the_time_in_utc_and_says_that_the_zone_is_not_known()
    {
        var output = await CallAsync("{}");

        Assert.That(output, Is.EqualTo(new ToolOutput(UtcOnly)));
    }

    [Test]
    public async Task Gives_the_local_time_in_the_zone_of_the_argument_or_of_the_request()
    {
        var asked = await CallAsync("""{"time_zone":"Asia/Tokyo"}""", "Europe/Oslo");
        var request = await CallAsync("{}", "Europe/Oslo");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asked.Content, Does.Contain("\"local\":\"2026-11-29T23:03:05+09:00\""));
            Assert.That(asked.Content, Does.Contain("\"time_zone\":\"Asia/Tokyo\""));
            Assert.That(request.Content, Does.Contain("\"local\":\"2026-11-29T15:03:05+01:00\""));
            Assert.That(request.Content, Does.Contain("\"local_weekday\":\"Sunday\""));
            Assert.That(request.Content, Does.Contain("\"text\":\"2026-11-29 15:03\""));
            Assert.That(request.Content, Does.Not.Contain("note"));
        }
    }

    [Test]
    public async Task Unknown_zone_of_the_model_is_an_error_and_of_the_request_is_ignored()
    {
        var asked = await CallAsync("""{"time_zone":"Mars/Olympus"}""");
        var request = await CallAsync("{}", "Mars/Olympus");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asked.IsError, Is.True);
            Assert.That(asked.Content, Does.StartWith("The time zone Mars/Olympus is not known."));
            Assert.That(request, Is.EqualTo(new ToolOutput(UtcOnly)));
        }
    }

    [Test]
    public async Task Converts_times_to_the_zone_and_the_format_of_the_locale_across_a_change()
    {
        var output = await CallAsync(
            """{"times":["2026-12-02T19:45:00Z","2026-07-01T12:00:00+00:00"]}""",
            "America/New_York",
            "en-GB"
        );
        var us = await CallAsync(
            """{"times":["2026-12-02T19:45:00Z"]}""",
            "America/New_York",
            "en-US"
        );

        var times = JsonDocument.Parse(output.Content).RootElement.GetProperty("times");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Member(times[0], "utc"), Is.EqualTo("2026-12-02T19:45:00Z"));
            Assert.That(Member(times[0], "local"), Is.EqualTo("2026-12-02T14:45:00-05:00"));
            Assert.That(Member(times[0], "text"), Is.EqualTo("02/12/2026 14:45"));
            Assert.That(Member(times[1], "local"), Is.EqualTo("2026-07-01T08:00:00-04:00"));
            Assert.That(Member(times[1], "text"), Is.EqualTo("01/07/2026 08:00"));
            Assert.That(us.Content, Does.Contain("\"text\":\"12/2/2026 2:45 PM\""));
        }
    }

    [Test]
    public async Task Times_without_a_zone_stay_in_utc_and_an_unknown_locale_is_ignored()
    {
        var output = await CallAsync(
            """{"times":["2026-12-02T19:45:00Z"]}""",
            locale: "xx-Unknown"
        );

        var time = JsonDocument.Parse(output.Content).RootElement.GetProperty("times")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(time.TryGetProperty("local", out _), Is.False);
            Assert.That(Member(time, "text"), Is.EqualTo("2026-12-02 19:45 UTC"));
        }
    }

    [TestCase("""{"times":"2026-12-02T19:45:00Z"}""")]
    [TestCase("""{"times":["yesterday"]}""")]
    [TestCase("""{"times":[7]}""")]
    public async Task Times_that_are_not_valid_are_an_error(string arguments)
    {
        var output = await CallAsync(arguments, "Europe/Oslo");

        Assert.That(output.IsError, Is.True);
    }

    [Test]
    public async Task More_times_than_the_limit_are_an_error()
    {
        var times = Enumerable.Repeat("\"2026-12-02T19:45:00Z\"", CurrentTime.MaxTimes + 1);

        var output = await CallAsync($$"""{"times":[{{string.Join(',', times)}}]}""");

        Assert.That(output.IsError, Is.True);
    }

    private static string? Member(JsonElement element, string name) =>
        element.GetProperty(name).GetString();

    private Task<ToolOutput> CallAsync(
        string arguments,
        string? timeZone = null,
        string? locale = null
    ) =>
        _tool.CallAsync(
            new ToolUser("token", 1, 2, timeZone, locale),
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!,
            default
        );
}
