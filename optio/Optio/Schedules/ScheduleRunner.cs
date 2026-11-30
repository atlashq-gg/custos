using Optio.Discord;
using Optio.Events;
using Optio.Storage;

namespace Optio.Schedules;

/// <summary>
/// The delivery of a run of a schedule (#141): the text of a reminder, or the answer of a
/// scheduled query (<see cref="ScheduledQuery"/>). It examines the permissions of the owner and
/// of the bot again for each target, and sends the text to each target that they permit. A
/// schedule with no target is a direct message to the owner. The owner gets a direct message for
/// each target that fails, with the cause. The outcome is <c>ok</c>, <c>partial</c> when some
/// targets fail, or <c>failed</c> when each target fails. A scheduled query with no answer gives
/// the outcome of <see cref="ScheduledQuery"/>. A run of an owner in a timeout gives the outcome
/// <c>timeout</c>, and sends nothing.
/// </summary>
internal sealed partial class ScheduleRunner(
    MessageTargets targets,
    IDiscordMessenger discord,
    IReminderPublisher publisher,
    ScheduledQuery query,
    IMemberTimeouts timeouts,
    ILogger<ScheduleRunner> logger
) : IScheduleRunner
{
    private static readonly ScheduleTarget[] Owner = [new(ScheduleTargetKind.Direct)];

    /// <summary>The texts of a run. A Discord message has <paramref name="Label"/> and
    /// <paramref name="Text"/>. A stream message has <paramref name="StreamLabel"/> and
    /// <paramref name="StreamText"/>. <paramref name="Name"/> names the run in the notice of a
    /// failed target.</summary>
    private sealed record Delivery(
        string Name,
        string Label,
        string Text,
        string StreamLabel,
        string StreamText
    );

    public async Task<string> RunAsync(ScheduledRun run, CancellationToken cancellationToken)
    {
        Delivery delivery;
        if (run.Kind == ScheduleKind.Query)
        {
            var answer = await query.AnswerAsync(run, cancellationToken);
            if (answer.Answer is not { } text)
                return answer.Outcome;
            delivery = new(
                $"the answer of the scheduled query {run.Id}",
                "Scheduled query",
                $"{run.Text}\n{text}",
                "Scheduled action",
                text
            );
        }
        else
        {
            delivery = new($"the reminder {run.Id}", "Reminder", run.Text, "Reminder", run.Text);
        }

        var (member, error) = await targets.MemberAsync(run.Guild, run.User, cancellationToken);
        if (member is null)
        {
            LogNoOwner(logger, run.Id, error!);
            return "failed";
        }
        // A member in a timeout gets nothing, and no message for each run.
        if (
            await timeouts.RefusalAsync(
                run.Guild,
                run.User,
                member.Member.TimeOutUntil,
                cancellationToken
            )
            is not null
        )
        {
            return "timeout";
        }

        var list = run.Targets.Count == 0 ? Owner : run.Targets;
        List<string> failures = [];
        foreach (var target in list)
        {
            string? cause;
            try
            {
                cause = await DeliverAsync(run, delivery, member, target, cancellationToken);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogTargetFailed(logger, e, run.Id, target.Kind);
                cause = "Discord or the stream did not answer.";
            }
            if (cause is not null)
            {
                var name = await targets.DescribeAsync(
                    run.Guild,
                    run.User,
                    target,
                    cancellationToken
                );
                failures.Add($"{name}: {cause}");
            }
        }

        if (failures.Count > 0)
            await NotifyOwnerAsync(run, delivery, failures, cancellationToken);
        return failures.Count == 0 ? "ok"
            : failures.Count < list.Count ? "partial"
            : "failed";
    }

    /// <summary>Sends the texts of the run to one target. Gives null, or the cause of a
    /// refusal.</summary>
    private async Task<string?> DeliverAsync(
        ScheduledRun run,
        Delivery delivery,
        MemberInGuild member,
        ScheduleTarget target,
        CancellationToken cancellationToken
    )
    {
        if (await targets.CheckTargetAsync(member, target, cancellationToken) is { } refusal)
            return refusal;
        switch (target.Kind)
        {
            case ScheduleTargetKind.Direct:
                await discord.DirectAsync(
                    run.User,
                    MessageTargets.DiscordText($"{delivery.Label}: {delivery.Text}"),
                    cancellationToken
                );
                return null;

            case ScheduleTargetKind.Channel:
                var roles = target.RoleIds ?? [];
                await discord.SendAsync(
                    target.ChannelId!.Value,
                    MessageTargets.DiscordText(
                        MessageTargets.Content(delivery.Label, run.User, roles, delivery.Text)
                    ),
                    roles,
                    target.Silent,
                    cancellationToken
                );
                return null;

            default:
                ulong? user =
                    target.Kind == ScheduleTargetKind.StreamUser ? target.UserId ?? run.User : null;
                var label = $"{delivery.StreamLabel}: ";
                if (user != run.User)
                {
                    var name = await discord.NameAsync(run.Guild, run.User, cancellationToken);
                    label = $"{delivery.StreamLabel} from {name}: ";
                }
                await publisher.PublishAsync(
                    run.Guild,
                    user,
                    MessageTargets.StreamText(label, delivery.StreamText),
                    $"schedule:{run.Id}",
                    cancellationToken
                );
                return null;
        }
    }

    /// <summary>Tells the owner which targets failed, in a direct message. A failure of this
    /// message only goes to the log.</summary>
    private async Task NotifyOwnerAsync(
        ScheduledRun run,
        Delivery delivery,
        List<string> failures,
        CancellationToken cancellationToken
    )
    {
        var text =
            $"Optio could not deliver {delivery.Name} to each target.\n"
            + string.Join("\n", failures.Select(f => $"- {f}"));
        try
        {
            await discord.DirectAsync(run.User, text, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogNoticeFailed(logger, e, run.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The schedule {Id} did not run: {Cause}")]
    private static partial void LogNoOwner(ILogger logger, string id, string cause);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "A target {Kind} of the schedule {Id} failed"
    )]
    private static partial void LogTargetFailed(
        ILogger logger,
        Exception exception,
        string id,
        ScheduleTargetKind kind
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The owner of the schedule {Id} did not get the notice of a failed target"
    )]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string id);
}
