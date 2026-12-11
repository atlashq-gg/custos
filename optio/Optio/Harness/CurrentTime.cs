using System.Globalization;
using System.Text.Json;

namespace Optio.Harness;

/// <summary>
/// The internal tool <c>optio_current_time</c> (#141). It gives the time in UTC with the weekday.
/// With an IANA time zone, it also gives the local time in that zone. Without the argument, the
/// zone is the zone of the query request, when the request has one. The harness calls it at the
/// start of each query (<see cref="OpeningCall"/>), so the model knows the time with no request.
/// With <c>times</c>, it converts UTC times of the tool results to local times (#249). Each time
/// has a text in the format of the locale of the request, so that the model does not convert or
/// format a time by itself.
/// </summary>
internal sealed class CurrentTime(TimeProvider time) : IInternalTool
{
    public const string Name = "current_time";

    public const string ModelName = $"{InternalToolSource.Service}_{Name}";

    public const string ZoneArgument = "time_zone";

    public const string TimesArgument = "times";

    public const int MaxTimes = 20;

    public CatalogTool Tool { get; } =
        new(
            Name,
            "Current time",
            "Gives the current date and time in UTC, with the weekday, and in the time zone of "
                + "the user, with the text to write in the answer. With time_zone, the local time "
                + "is in that zone. With times, it also gives each of these UTC times as a local "
                + "time, with its text. Optio calls it at the start of each question. Call it "
                + "again for another zone, for the time after a long wait, or to convert times.",
            JsonDocument
                .Parse(
                    $$"""
                    {
                      "type": "object",
                      "properties": {
                        "time_zone": {
                          "type": "string",
                          "description": "An IANA time zone, for example Europe/Oslo."
                        },
                        "times": {
                          "type": "array",
                          "items": { "type": "string" },
                          "maxItems": {{MaxTimes}},
                          "description": "UTC times in ISO 8601, for example 2026-12-02T19:45:00Z."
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

    internal static string CallId(string text) =>
        string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-'));

    public Task<ToolOutput> CallAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));

        // A zone of the model must be known. The zone of the request is only a default: a service
        // ignores a zone that it does not know (spec/06-query.md).
        var asked = ToolJson.Text(arguments, ZoneArgument);
        var name = asked ?? user.TimeZone;
        TimeZoneInfo? zone = null;
        if (name is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(name, out zone))
        {
            if (asked is not null)
            {
                return Error(
                    $"The time zone {asked} is not known. Use an IANA name, for example "
                        + "Europe/Oslo."
                );
            }
            name = null;
        }

        List<DateTimeOffset> times = [];
        if (arguments.TryGetValue(TimesArgument, out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxTimes)
                return Error($"Give times as a list of {MaxTimes} times at most.");
            foreach (var item in list.EnumerateArray())
            {
                if (!Parse(item, out var value))
                {
                    return Error(
                        $"The time {item} is not an ISO 8601 time. Use the form "
                            + "2026-12-02T19:45:00Z."
                    );
                }
                times.Add(value);
            }
        }

        var culture = Culture(user.Locale);
        Dictionary<string, object> output = new()
        {
            ["utc"] = Utc(now),
            ["utc_weekday"] = now.DayOfWeek.ToString(),
        };
        if (zone is not null)
        {
            var local = TimeZoneInfo.ConvertTime(now, zone);
            output["time_zone"] = name!;
            output["local"] = Iso(local);
            output["local_weekday"] = local.DayOfWeek.ToString();
        }
        else
        {
            output["note"] = "The time zone of the user is not known. Each text is in UTC.";
        }
        output["text"] = Text(now, zone, culture);
        if (times.Count > 0)
        {
            output["times"] = times
                .Select(t =>
                {
                    Dictionary<string, string> item = new() { ["utc"] = Utc(t) };
                    if (zone is not null)
                        item["local"] = Iso(TimeZoneInfo.ConvertTime(t, zone));
                    item["text"] = Text(t, zone, culture);
                    return item;
                })
                .ToList();
        }
        return Task.FromResult(new ToolOutput(ToolJson.Serialize(output)));
    }

    private static Task<ToolOutput> Error(string text) =>
        Task.FromResult(new ToolOutput(text, IsError: true));

    private static bool Parse(JsonElement item, out DateTimeOffset value)
    {
        value = default;
        return item.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                item.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out value
            );
    }

    private static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string Iso(DateTimeOffset value) =>
        value.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The text of a time for the answer: the short date and time of the locale, else a
    /// 24-hour clock. Without a zone, the time is in UTC and the text says so. The JSON of the
    /// output escapes a no-break space, such as the one before PM in en-US, so it is a
    /// space.</summary>
    private static string Text(DateTimeOffset value, TimeZoneInfo? zone, CultureInfo? culture)
    {
        var shown = zone is null ? value.ToUniversalTime() : TimeZoneInfo.ConvertTime(value, zone);
        var text = culture is null
            ? shown.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : shown.ToString("g", culture).Replace('\u202F', ' ').Replace('\u00A0', ' ');
        return zone is null ? $"{text} UTC" : text;
    }

    /// <summary>The culture of a BCP 47 locale, or null when the locale is not given or not
    /// known.</summary>
    private static CultureInfo? Culture(string? locale)
    {
        if (string.IsNullOrEmpty(locale))
            return null;
        try
        {
            return CultureInfo.GetCultureInfo(locale, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
