namespace Optio.Schedules;

/// <summary>How a schedule repeats.</summary>
public enum ScheduleRepeat
{
    /// <summary>One run only.</summary>
    None,

    /// <summary>Each day at the local time of the first run.</summary>
    Daily,

    /// <summary>Each week on the weekday and at the local time of the first run.</summary>
    Weekly,

    /// <summary>Each N hours after the first run.</summary>
    Hours,
}

/// <summary>
/// The repeat rule of a schedule (#141): the first run, the repeat, the hours of
/// <see cref="ScheduleRepeat.Hours"/>, and the IANA time zone of the daily and the weekly runs. A
/// daily or weekly run keeps the local time of the first run over a change of daylight saving
/// time. A local time that does not exist on a day moves forward by the gap. A local time that
/// occurs two times on a day runs at the first.
/// </summary>
internal sealed record ScheduleRule(
    DateTimeOffset FirstRun,
    ScheduleRepeat Repeat,
    int? RepeatHours,
    TimeZoneInfo Zone
)
{
    /// <summary>The interval of the rule, for the check of the shortest interval. Null for one
    /// run.</summary>
    public TimeSpan? Interval =>
        Repeat switch
        {
            ScheduleRepeat.Daily => TimeSpan.FromDays(1),
            ScheduleRepeat.Weekly => TimeSpan.FromDays(7),
            ScheduleRepeat.Hours => TimeSpan.FromHours(RepeatHours ?? 0),
            _ => null,
        };

    /// <summary>The first run after <paramref name="after"/>, or null when the rule has no more
    /// runs. A run that a stop of Optio missed does not come again: the next run is after the
    /// time of the late run.</summary>
    public DateTimeOffset? Next(DateTimeOffset after)
    {
        switch (Repeat)
        {
            case ScheduleRepeat.None:
                return FirstRun > after ? FirstRun : null;
            case ScheduleRepeat.Hours:
                if (FirstRun > after)
                    return FirstRun;
                var step = TimeSpan.FromHours(RepeatHours!.Value);
                var steps = (after - FirstRun).Ticks / step.Ticks + 1;
                return FirstRun + step * steps;
        }

        if (FirstRun > after)
            return FirstRun;
        var first = TimeZoneInfo.ConvertTime(FirstRun, Zone);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, Zone).DateTime);
        for (var day = 0; day <= 8; day++)
        {
            var candidate = date.AddDays(day);
            if (Repeat == ScheduleRepeat.Weekly && candidate.DayOfWeek != first.DayOfWeek)
                continue;
            var run = Resolve(Zone, candidate.ToDateTime(TimeOnly.FromDateTime(first.DateTime)));
            if (run > after)
                return run;
        }
        throw new InvalidOperationException("A daily or weekly rule has a run in 8 days.");
    }

    /// <summary>The instant of a local time in <paramref name="zone"/>, in UTC: the database
    /// keeps only UTC. A local time in the gap of a change moves forward by the gap. A local time
    /// that occurs two times gives the first.</summary>
    internal static DateTimeOffset Resolve(TimeZoneInfo zone, DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
