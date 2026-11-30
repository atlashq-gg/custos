using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Optio.Schedules;
using Optio.Storage;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The schedules in the database, and the scheduler. Needs Docker for
/// PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ScheduleStoreTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong User = FakeMembers.Reader;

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

    public ScheduleStoreTests() => _factory.Time.SetUtcNow(_now);

    public void Dispose() => _factory.Dispose();

    [TestCase("", "UTC", 60, null, "The text of a schedule has 1 to 500 characters.")]
    [TestCase("Shirts", "Mars/Olympus", 60, null, "The time zone Mars/Olympus is not known.")]
    [TestCase("Shirts", "UTC", -1, null, "The first run must be in the future.")]
    [TestCase("Shirts", "UTC", 60, 0, "A repeat in hours needs the number of hours.")]
    public async Task Schedule_that_is_not_valid_is_refused(
        string text,
        string zone,
        int minutes,
        int? hours,
        string error
    )
    {
        var repeat = hours is null ? ScheduleRepeat.None : ScheduleRepeat.Hours;

        var (row, refusal) = await CreateAsync(text, _now.AddMinutes(minutes), repeat, hours, zone);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(row, Is.Null);
            Assert.That(refusal, Is.EqualTo(error));
        }
    }

    [Test]
    public async Task Short_repeat_and_more_schedules_than_the_limit_are_refused()
    {
        var (_, shortRepeat) = await CreateAsync(
            "Shirts",
            _now.AddHours(1),
            ScheduleRepeat.Hours,
            hours: 1,
            minRepeatMinutes: 120
        );
        await CreateAsync("One", _now.AddHours(1));
        await CreateAsync("Two", _now.AddHours(1));
        var (_, full) = await CreateAsync("Three", _now.AddHours(1));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shortRepeat, Is.EqualTo("The shortest repeat is 120 minutes."));
            Assert.That(full, Does.StartWith("The member has 2 active schedules in this guild"));
        }
    }

    [Test]
    public async Task First_run_with_seconds_moves_to_the_next_minute()
    {
        var (late, _) = await CreateAsync("Late", _now.AddSeconds(75));
        var (exact, _) = await CreateAsync("Exact", _now.AddMinutes(3));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(late!.FirstRun, Is.EqualTo(_now.AddMinutes(2)));
            Assert.That(late.NextRun, Is.EqualTo(_now.AddMinutes(2)));
            Assert.That(exact!.FirstRun, Is.EqualTo(_now.AddMinutes(3)));
        }
    }

    [Test]
    public async Task Member_lists_gets_and_cancels_a_schedule_of_the_guild()
    {
        var (row, _) = await CreateAsync("Bring shirts", _now.AddHours(1));
        await using var scope = _factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ScheduleStore>();

        var listed = await store.ListAsync(Guild, User, default);
        var other = await store.GetAsync(Guild + 1, row!.Id, default);
        var stranger = await store.CancelAsync(Guild, User + 1, row.Id, User + 1, default);
        var cancelled = await store.CancelAsync(Guild, User, row.Id, User, default);
        var again = await store.CancelAsync(Guild, null, row.Id, 1, default);
        var after = await store.ListAsync(Guild, null, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(row.Id, Does.Match("^[a-z0-9]{8}$"));
            Assert.That(listed.Select(s => s.Text), Is.EqualTo(new[] { "Bring shirts" }));
            Assert.That(other, Is.Null);
            Assert.That(stranger, Is.False);
            Assert.That(cancelled, Is.True);
            Assert.That(again, Is.False);
            Assert.That(after, Is.Empty);
        }
    }

    [Test]
    public async Task Claim_gives_each_due_run_one_time_and_moves_the_next_run()
    {
        var (once, _) = await CreateAsync("Once", _now.AddMinutes(5));
        // A local time of a zone other than UTC: the database keeps only UTC.
        var (daily, _) = await CreateAsync(
            "Daily",
            _now.AddMinutes(5).ToOffset(TimeSpan.FromHours(1)),
            ScheduleRepeat.Daily,
            zone: "Europe/Oslo",
            approved: ["optio_discord_dm_me"]
        );
        // Optio was down for 3 days: the daily schedule runs one time, then at its next time.
        _factory.Time.Advance(TimeSpan.FromDays(3));

        var claims = await Task.WhenAll(ClaimAsync(), ClaimAsync());
        var second = await ClaimAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var rows = await scope
            .ServiceProvider.GetRequiredService<OptioDbContext>()
            .Schedules.AsNoTracking()
            .ToDictionaryAsync(s => s.Id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                claims.SelectMany(c => c).Select(r => r.Text),
                Is.EquivalentTo(new[] { "Once", "Daily" })
            );
            Assert.That(second, Is.Empty);
            Assert.That(
                claims.SelectMany(c => c).Single(r => r.Text == "Daily").ApprovedTools,
                Is.EqualTo(new[] { "optio_discord_dm_me" })
            );
            Assert.That(
                claims.SelectMany(c => c).Single(r => r.Text == "Once").ApprovedTools,
                Is.Empty
            );
            Assert.That(rows[once!.Id].State, Is.EqualTo(ScheduleState.Done));
            Assert.That(rows[daily!.Id].State, Is.EqualTo(ScheduleState.Active));
            Assert.That(
                rows[daily.Id].NextRun,
                Is.EqualTo(_now.AddMinutes(5).AddDays(3)).Within(TimeSpan.FromSeconds(1))
            );
        }
    }

    [Test]
    public async Task Scheduler_runs_each_due_run_and_keeps_the_outcome()
    {
        var (ok, _) = await CreateAsync("ok", _now.AddMinutes(1));
        var (fails, _) = await CreateAsync("fails", _now.AddMinutes(1));
        _factory.Time.Advance(TimeSpan.FromMinutes(2));
        var runner = new FakeRunner();
        var metrics = _factory.Services.GetRequiredService<OptioMetrics>();
        using var runs = new MetricCollector<long>(metrics.Meter, OptioMetrics.ScheduleRuns);
        var scheduler = new Scheduler(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            runner,
            metrics,
            _factory.Services.GetRequiredService<IOptions<OptioOptions>>(),
            _factory.Time,
            NullLogger<Scheduler>.Instance
        );

        var count = await scheduler.TickAsync(default);
        await using var scope = _factory.Services.CreateAsyncScope();
        var outcomes = await scope
            .ServiceProvider.GetRequiredService<OptioDbContext>()
            .Schedules.AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.LastOutcome);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(count, Is.EqualTo(2));
            Assert.That(runner.Runs.Select(r => r.Text), Is.EquivalentTo(new[] { "ok", "fails" }));
            Assert.That(outcomes[ok!.Id], Is.EqualTo("ok"));
            Assert.That(outcomes[fails!.Id], Is.EqualTo("failed"));
            Assert.That(
                runs.GetMeasurementSnapshot()
                    .Select(m =>
                        (
                            m.Tags[OptioMetrics.GuildTag],
                            m.Tags[OptioMetrics.KindTag],
                            m.Tags[OptioMetrics.OutcomeTag]
                        )
                    ),
                Is.EquivalentTo(
                    new (object?, object?, object?)[]
                    {
                        (Guild.ToString(), "reminder", "ok"),
                        (Guild.ToString(), "reminder", "failed"),
                    }
                )
            );
        }
    }

    private async Task<(ScheduleRow? Row, string? Error)> CreateAsync(
        string text,
        DateTimeOffset firstRun,
        ScheduleRepeat repeat = ScheduleRepeat.None,
        int? hours = null,
        string zone = "UTC",
        int? minRepeatMinutes = null,
        string[]? approved = null
    )
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<OptioOptions>>();
        var store = minRepeatMinutes is null
            ? scope.ServiceProvider.GetRequiredService<ScheduleStore>()
            : new ScheduleStore(
                scope.ServiceProvider.GetRequiredService<OptioDbContext>(),
                Options.Create(
                    new OptioOptions
                    {
                        MinRepeatMinutes = minRepeatMinutes.Value,
                        MaxSchedulesPerUser = options.Value.MaxSchedulesPerUser,
                    }
                ),
                _factory.Time,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduleStore>.Instance
            );
        return await store.CreateAsync(
            new NewSchedule(
                Guild,
                User,
                approved is null ? ScheduleKind.Reminder : ScheduleKind.Query,
                text,
                firstRun,
                repeat,
                hours,
                zone,
                ApprovedTools: approved
            ),
            default
        );
    }

    private async Task<List<ScheduledRun>> ClaimAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<ScheduleStore>()
            .ClaimDueAsync(Scheduler.ClaimLimit, default);
    }

    private sealed class FakeRunner : IScheduleRunner
    {
        public ConcurrentBag<ScheduledRun> Runs { get; } = [];

        public Task<string> RunAsync(ScheduledRun run, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            return run.Text == "fails"
                ? throw new InvalidOperationException("The delivery broke.")
                : Task.FromResult("ok");
        }
    }
}
