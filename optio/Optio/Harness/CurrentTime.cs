using System.Globalization;
using System.Text.Json;

namespace Optio.Harness;

/// <summary>
/// The internal tool <c>optio_current_time</c> (#141). It gives the time in UTC with the weekday.
/// With an IANA time zone, it also gives the local time in that zone. Without the argument, the
/// zone is the zone of the query request, when the request has one. The harness calls it at the
/// start of each query (<see cref="OpeningCall"/>), so the model knows the time with no request.
/// </summary>
internal sealed class CurrentTime(TimeProvider time) : IInternalTool
{
    public const string Name = "current_time";

    public const string ModelName = $"{InternalToolSource.Service}_{Name}";

    public const string ZoneArgument = "time_zone";

    public CatalogTool Tool { get; } =
        new(
            Name,
            "Current time",
            "Gives the current date and time in UTC, with the weekday. With time_zone, it also "
                + "gives the local date and time in that zone. Optio calls it at the start of each "
                + "question. Call it again for another zone, or for the time after a long wait.",
            JsonDocument
                .Parse(
                    """
                    {
                      "type": "object",
                      "properties": {
                        "time_zone": {
                          "type": "string",
                          "description": "An IANA time zone, for example Europe/Oslo."
                        }
                      }
                    }
                    """
                )
                .RootElement,
            ReadOnly: true
        );

    /// <summary>The call of the tool at the start of the query <paramref name="reference"/>. It
    /// has no argument, so the tool uses the zone of the request, and ignores an unknown one. The
    /// model API accepts only letters, digits, <c>_</c>, and <c>-</c> in a call ID, and the
    /// reference of a scheduled query has <c>:</c> (#182). Thus each other character is
    /// <c>-</c>.</summary>
    public static ToolCall OpeningCall(string reference) =>
        new($"optio-time-{CallId(reference)}", ModelName, new Dictionary<string, JsonElement>());

    private static string CallId(string text) =>
        string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-'));

    public Task<ToolOutput> CallAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        var asked = arguments.TryGetValue(ZoneArgument, out var value) ? value.GetString() : null;
        Dictionary<string, string> output = new()
        {
            ["utc"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["utc_weekday"] = now.DayOfWeek.ToString(),
        };

        // A zone of the model must be known. The zone of the request is only a default: a service
        // ignores a zone that it does not know (spec/06-query.md).
        var name = asked ?? user.TimeZone;
        if (name is not null)
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone))
            {
                var local = TimeZoneInfo.ConvertTime(now, zone);
                output["time_zone"] = name;
                output["local"] = local.ToString(
                    "yyyy-MM-ddTHH:mm:sszzz",
                    CultureInfo.InvariantCulture
                );
                output["local_weekday"] = local.DayOfWeek.ToString();
            }
            else if (asked is not null)
            {
                return Task.FromResult(
                    new ToolOutput(
                        $"The time zone {asked} is not known. Use an IANA name, for example "
                            + "Europe/Oslo.",
                        IsError: true
                    )
                );
            }
        }
        return Task.FromResult(new ToolOutput(ToolJson.Serialize(output)));
    }
}
