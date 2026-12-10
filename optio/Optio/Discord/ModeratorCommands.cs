using System.Globalization;
using System.Text;
using NetCord;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using Optio.Queries;
using Optio.Schedules;
using Optio.Storage;

namespace Optio.Discord;

/// <summary>
/// <c>/optiomod</c>, the commands of the moderators of Optio in a guild (#141). A moderator has a
/// role of <see cref="AccessSettings.ModeratorRoleIds"/>, or is an administrator. A moderator is
/// not always an administrator, so Discord shows the command to each member, and each handler has
/// the precondition <see cref="RequireModeratorAttribute"/>. Each reply is ephemeral, and each
/// change writes an audit line.
/// </summary>
[SlashCommand(
    Name,
    "Moderate Optio in this guild",
    Contexts = [InteractionContextType.Guild],
    IntegrationTypes = [ApplicationIntegrationType.GuildInstall]
)]
public sealed class ModeratorCommands : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string Name = "optiomod";

    /// <summary>The longest timeout with an end: 10 years. A longer timeout has no end.</summary>
    public const long MaxTimeoutSeconds = 315_360_000;

    /// <summary>The most timeouts in the reply of <c>timeout list</c>.</summary>
    private const int MaxListed = 25;

    /// <summary>The end of a timeout as a text: <c> until</c> and a Discord timestamp, or
    /// <c> with no end</c>.</summary>
    private static string Until(DateTimeOffset? end) =>
        end is { } time
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" until <t:{time.ToUnixTimeSeconds()}:f>"
            )
            : " with no end";

    /// <summary>
    /// The cause when a moderator cannot give the user a timeout, else null. Optio gives no
    /// timeout to a bot, to a user who is not a member, to an administrator or the owner of the
    /// guild, or to another moderator.
    /// </summary>
    internal static string? TargetRefusal(
        bool isBot,
        MemberAccess target,
        GuildSettings settings
    ) =>
        isBot ? "Optio gives no timeout to a bot."
        : target.State == MemberState.NotMember ? "The user is not a member of this guild."
        : target.State != MemberState.Member ? "Discord did not answer. Try again later."
        : target.IsAdministrator ? "Optio gives no timeout to an administrator."
        : MemberLimit.IsModerator(settings, target) ? "Optio gives no timeout to a moderator."
        : null;

    [SubSlashCommand("timeout", "The timeouts of the members in Optio")]
    public sealed class TimeoutCommands(
        GuildSettingsStore settings,
        IServiceProvider services,
        TimeProvider time
    ) : ApplicationCommandModule<ApplicationCommandContext>
    {
        // The services of Optio are internal, so the public module gets them here.
        private MemberTimeoutStore Store => services.GetRequiredService<MemberTimeoutStore>();

        private IMemberDirectory Members => services.GetRequiredService<IMemberDirectory>();

        private IDiscordMessenger Discord => services.GetRequiredService<IDiscordMessenger>();

        [RequireModerator]
        [SubSlashCommand("set", "Give a member a timeout in Optio")]
        public async Task<InteractionMessageProperties> SetAsync(
            [SlashCommandParameter(Name = "user", Description = "The member")] User user,
            [SlashCommandParameter(
                Name = "seconds",
                Description = "The length in seconds. None: no end",
                MinValue = 1,
                MaxValue = MaxTimeoutSeconds
            )]
                long? seconds = null,
            [SlashCommandParameter(
                Name = "reason",
                Description = "The reason, for the member",
                MaxLength = MemberTimeoutStore.MaxReason
            )]
                string? reason = null
        )
        {
            var guild = Context.Interaction.GuildId!.Value;
            var target = await Members.AccessAsync(guild, user.Id, CancellationToken.None);
            var guildSettings = await settings.GetAsync(guild, CancellationToken.None);
            if (TargetRefusal(user.IsBot, target, guildSettings) is { } refusal)
                return SettingsReplies.Text(refusal);

            DateTimeOffset? end = seconds is { } length
                ? time.GetUtcNow().AddSeconds(length)
                : null;
            reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            await Store.SetAsync(guild, user.Id, end, reason, Context.User.Id, default);
            var notified = await NotifyAsync(
                user.Id,
                $"A moderator gave you a timeout in Optio in the guild {GuildName()}{Until(end)}. "
                    + "You cannot ask Optio or make a schedule, and your schedules do not run."
                    + (reason is null ? "" : $"\nReason: {reason}")
            );
            return SettingsReplies.Text(
                $"<@{user.Id}> has a timeout in Optio{Until(end)}." + Notice(notified)
            );
        }

        [RequireModerator]
        [SubSlashCommand("remove", "Remove the timeout of a member in Optio")]
        public async Task<InteractionMessageProperties> RemoveAsync(
            [SlashCommandParameter(Name = "user", Description = "The member")] User user
        )
        {
            var guild = Context.Interaction.GuildId!.Value;
            if (!await Store.RemoveAsync(guild, user.Id, Context.User.Id, default))
                return SettingsReplies.Text($"<@{user.Id}> has no timeout in Optio.");
            var notified = await NotifyAsync(
                user.Id,
                $"A moderator removed your timeout in Optio in the guild {GuildName()}."
            );
            return SettingsReplies.Text(
                $"<@{user.Id}> has no timeout in Optio now." + Notice(notified)
            );
        }

        [RequireModerator]
        [SubSlashCommand("list", "The members of this guild in a timeout in Optio")]
        public async Task<InteractionMessageProperties> ListAsync()
        {
            var timeouts = await Store.ListAsync(
                Context.Interaction.GuildId!.Value,
                CancellationToken.None
            );
            if (timeouts.Count == 0)
                return SettingsReplies.Text("No member of this guild has a timeout in Optio.");
            var text = new StringBuilder(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Members in a timeout in Optio: {timeouts.Count}."
                )
            );
            foreach (var timeout in timeouts.Take(MaxListed))
            {
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"\n- <@{timeout.UserId}>{Until(timeout.EndsAt)}"
                );
                if (timeout.Reason is { } reason)
                    text.Append(": ").Append(reason.ReplaceLineEndings(" "));
            }
            if (timeouts.Count > MaxListed)
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"\nThe list shows the newest {MaxListed}."
                );
            return SettingsReplies.Text(MessageTargets.DiscordText(text.ToString()));
        }

        private string GuildName() => Context.Guild?.Name ?? "of this command";

        /// <summary>A direct message to the member. False when Discord refused it.</summary>
        private async Task<bool> NotifyAsync(ulong user, string text)
        {
            try
            {
                await Discord.DirectAsync(user, text, CancellationToken.None);
                return true;
            }
            catch (Exception e) when (e is RestException or HttpRequestException)
            {
                return false;
            }
        }

        private static string Notice(bool notified) =>
            notified ? "" : " Optio could not send a direct message to the member.";
    }

    [SubSlashCommand("schedules", "The schedules of the members of this guild")]
    public sealed class ScheduleCommands(IServiceProvider services)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireModerator]
        [SubSlashCommand("list", "The active schedules of the guild, or of one member")]
        public Task<InteractionMessageProperties> ListAsync(
            [SlashCommandParameter(Name = "user", Description = "A member")] User? user = null
        ) => ReplyAsync(r => r.ModeratorListAsync(Guild, user?.Id, default));

        [RequireModerator]
        [SubSlashCommand("search", "The active schedules that hold a text or a name")]
        public Task<InteractionMessageProperties> SearchAsync(
            [SlashCommandParameter(
                Name = "text",
                Description = "A text, or the name of a channel, a role, or a member",
                MinLength = 1,
                MaxLength = 100
            )]
                string text
        ) => ReplyAsync(r => r.SearchAsync(Guild, text, default));

        [RequireModerator]
        [SubSlashCommand("view", "A schedule of the guild in full, with its owner")]
        public Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the schedule")] string id
        ) => ReplyAsync(r => r.ModeratorViewAsync(Guild, id, default));

        [RequireModerator]
        [SubSlashCommand("cancel", "Cancel a schedule of the guild, and tell the owner why")]
        public Task<InteractionMessageProperties> CancelAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the schedule")] string id,
            [SlashCommandParameter(
                Name = "reason",
                Description = "The reason, for the owner",
                MaxLength = MemberTimeoutStore.MaxReason
            )]
                string reason
        ) =>
            ReplyAsync(r =>
                r.ModeratorCancelAsync(
                    Guild,
                    Context.Guild?.Name ?? "of this command",
                    id,
                    reason,
                    Context.User.Id,
                    default
                )
            );

        private ulong Guild => Context.Interaction.GuildId!.Value;

        private async Task<InteractionMessageProperties> ReplyAsync(
            Func<ScheduleReplies, Task<string>> work
        ) => SettingsReplies.Text(await ScheduleReplies.ReplyAsync(services, work));
    }

    [SubSlashCommand("memories", "The memories of Optio in this guild")]
    public sealed class MemoryCommands(IServiceProvider services)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireModerator]
        [SubSlashCommand("list", "The memories of the guild, or the memories of one member")]
        public Task<InteractionMessageProperties> ListAsync(
            [SlashCommandParameter(Name = "user", Description = "The member who made them")]
                User? user = null
        ) => ReplyAsync(r => r.ModeratorListAsync(Guild, user?.Id, default));

        [RequireModerator]
        [SubSlashCommand("search", "The memories whose title or text holds a text")]
        public Task<InteractionMessageProperties> SearchAsync(
            [SlashCommandParameter(
                Name = "text",
                Description = "A text",
                MinLength = 1,
                MaxLength = 100
            )]
                string text
        ) => ReplyAsync(r => r.SearchAsync(Guild, text, default));

        [RequireModerator]
        [SubSlashCommand("view", "A memory of the guild in full")]
        public Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the memory")] string id
        ) => ReplyAsync(r => r.ModeratorViewAsync(Guild, id, default));

        [RequireModerator]
        [SubSlashCommand("delete", "Delete a memory of the guild, and tell its creator why")]
        public Task<InteractionMessageProperties> DeleteAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the memory")] string id,
            [SlashCommandParameter(
                Name = "reason",
                Description = "The reason, for the creator",
                MaxLength = MemberTimeoutStore.MaxReason
            )]
                string reason
        ) =>
            ReplyAsync(r =>
                r.ModeratorDeleteAsync(
                    Guild,
                    Context.Guild?.Name ?? "of this command",
                    id,
                    reason,
                    Context.User.Id,
                    default
                )
            );

        private ulong Guild => Context.Interaction.GuildId!.Value;

        private async Task<InteractionMessageProperties> ReplyAsync(
            Func<MemoryReplies, Task<string>> work
        ) => SettingsReplies.Text(await MemoryReplies.ReplyAsync(services, work));
    }
}

/// <summary>Only a moderator of Optio in the guild can use the command: an administrator, or a
/// member with a role of <see cref="AccessSettings.ModeratorRoleIds"/>.</summary>
public sealed class RequireModeratorAttribute : PreconditionAttribute<ApplicationCommandContext>
{
    public override async ValueTask<PreconditionResult> EnsureCanExecuteAsync(
        ApplicationCommandContext context,
        IServiceProvider? serviceProvider
    )
    {
        if (context.Interaction.GuildId is not { } guild)
            return PreconditionResult.Fail("Use this command in a guild.");
        var settings = await serviceProvider!
            .GetRequiredService<GuildSettingsStore>()
            .GetAsync(guild, CancellationToken.None);
        return MemberLimit.IsModerator(settings, MemberAccess.Of(context.User))
            ? PreconditionResult.Success
            : PreconditionResult.Fail("Only a moderator of Optio can use this command.");
    }
}
