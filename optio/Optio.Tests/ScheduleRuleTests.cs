using Optio.Schedules;

namespace Optio.Tests;

public sealed class ScheduleRuleTests
{
    private static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    [Test]
    public void One_run_has_no_run_after_it()
    {
        var first = At("2026-12-01T09:00:00+01:00");
        var rule = new ScheduleRule(first, ScheduleRepeat.None, null, Oslo);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rule.Next(first.AddHours(-1)), Is.EqualTo(first));
            Assert.That(rule.Next(first), Is.Null);
        }
    }

    [Test]
    public void Hours_repeat_after_the_first_run_and_skip_the_missed_runs()
    {
        var first = At("2026-12-01T09:00:00Z");
        var rule = new ScheduleRule(first, ScheduleRepeat.Hours, 6, TimeZoneInfo.Utc);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rule.Next(first), Is.EqualTo(At("2026-12-01T15:00:00Z")));
            // Optio was down from 15:00 to 22:10: the next run after the late run is at 03:00.
            Assert.That(
                rule.Next(At("2026-12-01T22:10:00Z")),
                Is.EqualTo(At("2026-12-02T03:00:00Z"))
            );
        }
    }

    [Test]
    public void Daily_run_keeps_the_local_time_over_a_change_of_daylight_saving_time()
    {
        var rule = new ScheduleRule(
            At("2026-03-27T09:00:00+01:00"),
            ScheduleRepeat.Daily,
            null,
            Oslo
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                rule.Next(At("2026-03-28T09:00:00+01:00")),
                Is.EqualTo(At("2026-03-29T09:00:00+02:00"))
            );
            Assert.That(
                rule.Next(At("2026-03-28T07:00:00+01:00")),
                Is.EqualTo(At("2026-03-28T09:00:00+01:00"))
            );
        }
    }

    [Test]
    public void Local_time_in_the_gap_moves_forward_and_a_repeated_time_runs_at_the_first()
    {
        var spring = new ScheduleRule(
            At("2026-03-27T02:30:00+01:00"),
            ScheduleRepeat.Daily,
            null,
            Oslo
        );
        var autumn = new ScheduleRule(
            At("2026-10-23T02:30:00+02:00"),
            ScheduleRepeat.Daily,
            null,
            Oslo
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                spring.Next(At("2026-03-28T03:00:00+01:00")),
                Is.EqualTo(At("2026-03-29T03:00:00+02:00"))
            );
            Assert.That(
                autumn.Next(At("2026-10-24T03:00:00+02:00")),
                Is.EqualTo(At("2026-10-25T02:30:00+02:00"))
            );
        }
    }

    [Test]
    public void Weekly_run_keeps_the_weekday_of_the_first_run()
    {
        // 2026-12-01 is a Tuesday.
        var rule = new ScheduleRule(
            At("2026-12-01T18:00:00+01:00"),
            ScheduleRepeat.Weekly,
            null,
            Oslo
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                rule.Next(At("2026-12-01T18:00:00+01:00")),
                Is.EqualTo(At("2026-12-08T18:00:00+01:00"))
            );
            Assert.That(
                rule.Next(At("2026-12-10T12:00:00+01:00")),
                Is.EqualTo(At("2026-12-15T18:00:00+01:00"))
            );
            Assert.That(rule.Interval, Is.EqualTo(TimeSpan.FromDays(7)));
        }
    }

    private static DateTimeOffset At(string text) =>
        DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
