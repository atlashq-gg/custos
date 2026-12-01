using System.Globalization;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Grants;
using Optio.Harness;
using Optio.Queries;
using Optio.Storage;

namespace Optio.Schedules;

/// <summary>The answer of a run of a scheduled query, or null with the outcome of a run that
/// gave no answer.</summary>
internal sealed record ScheduledAnswer(string? Answer, string Outcome);

/// <summary>
/// A run of a scheduled query (#141). It examines the membership, the query roles, and the limits
/// of the owner, as a query does. Then it refreshes the grant of the owner (ADR 0009), and runs
/// one part of the harness with the read tools and the approved write tools, with no question.
/// The owner gets a direct message when the run gives no answer, with the cause. A run with no
/// grant gives no message: the owner got one when the grant ended. A run of an owner in a
/// timeout gives no message either.
/// </summary>
internal sealed partial class ScheduledQuery(
    QueryLimits limits,
    QueryHarness harness,
    IDiscordMessenger discord,
    IServiceScopeFactory scopes,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<ScheduledQuery> logger
)
{
    /// <summary>The direct message when a refresh ends the grant of the owner. It goes one time,
    /// because Optio deletes the grant.</summary>
    public const string GrantEnded =
        "Optio deleted your grant for scheduled queries: the authorization server refused it. It "
        + "was revoked, or it was not used for too long. Your scheduled queries do not run until "
        + "you give a new grant with /optio grant.";

    /// <summary>The owner of the usage rows of a run.</summary>
    private const string Owner = "scheduler";

    public async Task<ScheduledAnswer> AnswerAsync(
        ScheduledRun run,
        CancellationToken cancellationToken
    )
    {
        var client = new QueryClient($"schedule-{run.Id}", run.Guild, run.User);
        var check = await limits.CheckAsync(client, cancellationToken);
        if (check.Refusal is { } refusal)
        {
            // A member in a timeout gets no message for each run.
            if (refusal.Type == MemberTimeouts.ProblemType)
                return new(null, "timeout");
            await NotifyAsync(run, refusal.Problem!, cancellationToken);
            return new(
                null,
                refusal.Status == StatusCodes.Status503ServiceUnavailable ? "failed" : "refused"
            );
        }

        string token;
        await using (var scope = scopes.CreateAsyncScope())
        {
            if (scope.ServiceProvider.GetService<GrantFlow>() is not { } grants)
                return new(null, "no_grant");
            var (outcome, accessToken) = await grants.RefreshAsync(run.User, cancellationToken);
            switch (outcome)
            {
                case RefreshOutcome.NoGrant:
                    return new(null, "no_grant");
                case RefreshOutcome.Ended:
                    await DirectAsync(run, GrantEnded, cancellationToken);
                    return new(null, "no_grant");
                case RefreshOutcome.Unavailable:
                    await NotifyAsync(
                        run,
                        "The authorization server did not answer. Optio tries again at the next "
                            + "run.",
                        cancellationToken
                    );
                    return new(null, "failed");
            }
            token = accessToken!;
        }

        var now = time.GetUtcNow();
        var query = new QueryRecord(
            Reference(run.Id, run.Due),
            client.Key,
            run.Guild,
            run.User,
            run.Text,
            NewConversation: true,
            QueryStates.Working,
            null,
            null,
            null,
            Owner,
            now,
            TimeZone: run.TimeZone
        );
        try
        {
            var result = await harness.RunAsync(
                query,
                new ToolUser(token, run.Guild, run.User, run.TimeZone),
                [],
                await limits.PromptsAsync(client, cancellationToken),
                now + options.Value.PartBudget,
                _ => Task.CompletedTask,
                cancellationToken,
                approved: run.ApprovedTools
            );
            return new(((PartAnswer)result).Answer, "ok");
        }
        catch (QueryFailedException e)
        {
            await NotifyAsync(run, e.Message, cancellationToken);
            return new(null, "failed");
        }
        catch (ChangeUnknownException e)
        {
            LogChangeUnknown(logger, e, run.Id);
            await NotifyAsync(
                run,
                "A change failed. Its result is not known. Look at the records.",
                cancellationToken
            );
            return new(null, "result_unknown");
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogRunFailed(logger, e, run.Id);
            await NotifyAsync(run, "The query failed.", cancellationToken);
            return new(null, "failed");
        }
    }

    /// <summary>The reference of the run of the schedule <paramref name="id"/> at
    /// <paramref name="due"/>.</summary>
    public static string Reference(string id, DateTimeOffset due) =>
        string.Create(CultureInfo.InvariantCulture, $"schedule:{id}:{due:yyyyMMddHHmm}");

    /// <summary>Tells the owner why the run gave no answer.</summary>
    private Task NotifyAsync(ScheduledRun run, string cause, CancellationToken cancellationToken) =>
        DirectAsync(
            run,
            $"Optio did not answer the scheduled query {run.Id}: {cause}",
            cancellationToken
        );

    /// <summary>A direct message to the owner. A failure only goes to the log.</summary>
    private async Task DirectAsync(
        ScheduledRun run,
        string text,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await discord.DirectAsync(run.User, text, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogNoticeFailed(logger, e, run.Id);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "A change of the scheduled query {Id} failed. Its result is not known"
    )]
    private static partial void LogChangeUnknown(ILogger logger, Exception exception, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The scheduled query {Id} failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception, string id);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The owner of the scheduled query {Id} did not get a direct message"
    )]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string id);
}
