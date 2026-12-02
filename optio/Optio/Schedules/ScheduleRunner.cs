using Optio.Discord;
using Optio.Events;
using Optio.Storage;

namespace Optio.Schedules;

/// <summary>
/// The run of a schedule (#141). A scheduled query runs in <see cref="ScheduledQuery"/>, and gives
/// its outcome: Optio sends no answer (#212). A reminder sends its text. The run examines the
/// permissions of the owner and of the bot again for each target, and sends the text to each
/// target that they permit. A reminder with no target is a direct message to the owner. The owner
/// gets a direct message for each target that fails, with the cause. The outcome is <c>ok</c>,
/// <c>partial</c> when some targets fail, or <c>failed</c> when each target fails. A run of an
/// owner in a timeout gives the outcome <c>timeout</c>, and sends nothing.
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
    private const string Label = "Reminder";

    public async Task<string> RunAsync(ScheduledRun run, CancellationToken cancellationToken)
    {
        if (run.Kind == ScheduleKind.Query)
            return await query.RunAsync(run, cancellationToken);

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

        var list = ScheduleTarget.OfRun(run.Kind, run.Targets);
        List<string> failures = [];
        foreach (var target in list)
        {
            string? cause;
            try
            {
                cause = await DeliverAsync(run, member, target, cancellationToken);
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
            await NotifyOwnerAsync(run, failures, cancellationToken);
        return failures.Count == 0 ? "ok"
            : failures.Count < list.Count ? "partial"
            : "failed";
    }

    /// <summary>Sends the texts of the run to one target. Gives null, or the cause of a
    /// refusal.</summary>
    private async Task<string?> DeliverAsync(
        ScheduledRun run,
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
                    MessageTargets.DiscordText($"{Label}: {run.Text}"),
                    cancellationToken
                );
                return null;

            case ScheduleTargetKind.Channel:
                var roles = target.RoleIds ?? [];
                await discord.SendAsync(
                    target.ChannelId!.Value,
                    MessageTargets.DiscordText(
                        MessageTargets.Content(Label, run.User, roles, run.Text)
                    ),
                    roles,
                    target.Silent,
                    cancellationToken
                );
                return null;

            default:
                ulong? user =
                    target.Kind == ScheduleTargetKind.StreamUser ? target.UserId ?? run.User : null;
                var label = $"{Label}: ";
                if (user != run.User)
                {
                    var name = await discord.NameAsync(run.Guild, run.User, cancellationToken);
                    label = $"{Label} from {name}: ";
                }
                await publisher.PublishAsync(
                    run.Guild,
                    user,
                    MessageTargets.StreamText(label, run.Text),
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
        List<string> failures,
        CancellationToken cancellationToken
    )
    {
        var text =
            $"Optio could not deliver the reminder {run.Id} to each target.\n"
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
