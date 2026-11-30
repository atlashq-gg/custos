using Microsoft.Extensions.Options;
using Optio.Harness;
using Optio.Storage;
using Optio.Telemetry;

namespace Optio.Schedules;

/// <summary>Runs a claimed run of a schedule, and gives its outcome, for example
/// <c>ok</c>.</summary>
internal interface IScheduleRunner
{
    Task<string> RunAsync(ScheduledRun run, CancellationToken cancellationToken);
}

/// <summary>
/// The scheduler (#141). Each <see cref="OptioOptions.SchedulePollSeconds"/>, it claims the due
/// runs and runs them at the same time. Each instance of Optio has a scheduler, and the claim
/// gives each run to one instance. A run that fails, or that a stop of Optio interrupts, does not
/// run again. Each run writes a line to the log, and counts in
/// <see cref="OptioMetrics.ScheduleRuns"/>.
/// </summary>
internal sealed partial class Scheduler(
    IServiceScopeFactory scopes,
    IScheduleRunner runner,
    OptioMetrics metrics,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<Scheduler> logger
) : BackgroundService
{
    /// <summary>The most runs of one claim.</summary>
    public const int ClaimLimit = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(options.Value.SchedulePollSeconds),
            time
        );
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                LogClaimFailed(logger, e);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Claims the due runs and runs them. Gives the number of runs.</summary>
    public async Task<int> TickAsync(CancellationToken cancellationToken)
    {
        List<ScheduledRun> runs;
        await using (var scope = scopes.CreateAsyncScope())
        {
            runs = await scope
                .ServiceProvider.GetRequiredService<ScheduleStore>()
                .ClaimDueAsync(ClaimLimit, cancellationToken);
        }
        await Task.WhenAll(runs.Select(r => RunAsync(r, cancellationToken)));
        return runs.Count;
    }

    private async Task RunAsync(ScheduledRun run, CancellationToken cancellationToken)
    {
        string outcome;
        try
        {
            outcome = await runner.RunAsync(run, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogRunFailed(logger, e, run.Id);
            outcome = "failed";
        }
        LogRun(logger, run.Id, run.Guild, run.User, run.Kind, outcome);
        metrics.ScheduleRun(run.Guild, ScheduleTools.KindName(run.Kind), outcome);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope
                .ServiceProvider.GetRequiredService<ScheduleStore>()
                .FinishAsync(run.Id, outcome, CancellationToken.None);
        }
        catch (Exception e)
        {
            LogFinishFailed(logger, e, run.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The claim of the due schedules failed")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run of the schedule {Id} failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception, string id);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The outcome of the run of the schedule {Id} was not saved"
    )]
    private static partial void LogFinishFailed(ILogger logger, Exception exception, string id);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Schedule run: schedule {Id}, guild {Guild}, user {User}, kind {Kind}, "
            + "outcome {Outcome}"
    )]
    private static partial void LogRun(
        ILogger logger,
        string id,
        ulong guild,
        ulong user,
        ScheduleKind kind,
        string outcome
    );
}
