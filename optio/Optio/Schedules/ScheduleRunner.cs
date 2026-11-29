using System.Globalization;
using Optio.Discord;
using Optio.Events;
using Optio.Storage;

namespace Optio.Schedules;

/// <summary>
/// The delivery of a run of a reminder (#141). It examines the permissions of the owner and of the
/// bot again for each target, and sends the reminder to each target that they permit. A reminder
/// with no target is a direct message to the owner. The owner gets a direct message for each
/// target that fails, with the cause. The outcome is <c>ok</c>, <c>partial</c> when some targets
/// fail, or <c>failed</c> when each target fails.
/// </summary>
internal sealed partial class ScheduleRunner(
    MessageTargets targets,
    IDiscordMessenger discord,
    IReminderPublisher publisher,
    ILogger<ScheduleRunner> logger
) : IScheduleRunner
{
    private static readonly ScheduleTarget[] Owner = [new(ScheduleTargetKind.Direct)];

    public async Task<string> RunAsync(ScheduledRun run, CancellationToken cancellationToken)
    {
        // A scheduled query comes with M65.
        if (run.Kind != ScheduleKind.Reminder)
            return "not_supported";

        var (member, error) = await targets.MemberAsync(run.Guild, run.User, cancellationToken);
        if (member is null)
        {
            LogNoOwner(logger, run.Id, error!);
            return "failed";
        }

        var list = run.Targets.Count == 0 ? Owner : run.Targets;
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
                failures.Add($"{Describe(member, target)}: {cause}");
        }

        if (failures.Count > 0)
            await NotifyOwnerAsync(run, failures, cancellationToken);
        return failures.Count == 0 ? "ok"
            : failures.Count < list.Count ? "partial"
            : "failed";
    }

    /// <summary>Sends the reminder to one target. Gives null, or the cause of a
    /// refusal.</summary>
    private async Task<string?> DeliverAsync(
        ScheduledRun run,
        MemberInGuild member,
        ScheduleTarget target,
        CancellationToken cancellationToken
    )
    {
        switch (target.Kind)
        {
            case ScheduleTargetKind.Direct:
                await discord.DirectAsync(run.User, $"Reminder: {run.Text}", cancellationToken);
                return null;

            case ScheduleTargetKind.Channel:
                var roles = target.RoleIds ?? [];
                if (
                    MessageTargets.CheckMessage(member, target.ChannelId ?? 0, roles) is { } refusal
                )
                {
                    return refusal;
                }
                await discord.SendAsync(
                    target.ChannelId!.Value,
                    MessageTargets.Content("Reminder", run.User, roles, run.Text),
                    roles,
                    target.Silent,
                    cancellationToken
                );
                return null;

            default:
                ulong? user =
                    target.Kind == ScheduleTargetKind.StreamUser ? target.UserId ?? run.User : null;
                if (await targets.CheckStreamAsync(member, user, cancellationToken) is { } denied)
                    return denied;
                var label = "Reminder: ";
                if (user != run.User)
                {
                    var name = await discord.NameAsync(run.Guild, run.User, cancellationToken);
                    label = $"Reminder from {name}: ";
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

    /// <summary>The target for the owner: the name of the channel, or the kind.</summary>
    private static string Describe(MemberInGuild member, ScheduleTarget target) =>
        target.Kind switch
        {
            ScheduleTargetKind.Direct => "Direct message",
            ScheduleTargetKind.Channel => ChannelPermissions
                .Targets(member.Guild.Guild)
                .FirstOrDefault(c => c.Id == target.ChannelId)
                is { } channel
                ? $"#{ChannelPermissions.Name(channel)}"
                : string.Create(CultureInfo.InvariantCulture, $"Channel {target.ChannelId}"),
            ScheduleTargetKind.StreamUser => "Stream of a member",
            _ => "Stream of the guild",
        };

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
