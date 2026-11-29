using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Optio.Harness;

namespace Optio.Tests;

public sealed class CurrentTimeTests
{
    private readonly CurrentTime _tool = new(
        new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 14, 3, 5, 789, TimeSpan.Zero))
    );

    [Test]
    public async Task Gives_the_time_in_utc_with_the_weekday()
    {
        var output = await CallAsync("{}");

        Assert.That(
            output,
            Is.EqualTo(new ToolOutput("""{"utc":"2026-11-29T14:03:05Z","utc_weekday":"Sunday"}"""))
        );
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
            Assert.That(
                request,
                Is.EqualTo(
                    new ToolOutput("""{"utc":"2026-11-29T14:03:05Z","utc_weekday":"Sunday"}""")
                )
            );
        }
    }

    private Task<ToolOutput> CallAsync(string arguments, string? timeZone = null) =>
        _tool.CallAsync(
            new ToolUser("token", 1, 2, timeZone),
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!,
            default
        );
}
