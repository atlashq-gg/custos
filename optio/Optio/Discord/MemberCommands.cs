using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Optio.Grants;
using Optio.Queries;
using Optio.Schedules;
using Optio.Storage;

namespace Optio.Discord;

/// <summary>
/// <c>/optio</c>, the commands of each member. The member facts come from the interaction, so a
/// command needs no request to Discord. The check of the permission is the query access of the
/// guild: a member who cannot ask Optio gets only that answer. A member can always revoke the own
/// grant.
/// </summary>
[SlashCommand(
    "optio",
    "Optio",
    Contexts = [InteractionContextType.Guild],
    IntegrationTypes = [ApplicationIntegrationType.GuildInstall]
)]
public sealed class MemberCommands(
    UsageReport report,
    GuildSettingsStore settings,
    IServiceProvider services
) : ApplicationCommandModule<ApplicationCommandContext>
{
    private const string NoGrant = "Optio has no grant in this deployment.";

    [SubSlashCommand("usage", "Your use of Optio in the last hour")]
    public async Task<InteractionMessageProperties> UsageAsync() =>
        SettingsReplies.Text(
            await report.MemberAsync(
                Context.Interaction.GuildId!.Value,
                Context.User.Id,
                Access(),
                CancellationToken.None
            )
        );

    [SubSlashCommand("grant", "A link to give Optio a grant for your scheduled queries")]
    public async Task<InteractionMessageProperties> GrantAsync()
    {
        if (services.GetService<GrantFlow>() is not { } grants)
            return SettingsReplies.Text(NoGrant);
        var guildSettings = await settings.GetAsync(
            Context.Interaction.GuildId!.Value,
            CancellationToken.None
        );
        if (!MemberLimit.CanAsk(guildSettings, Access()))
            return SettingsReplies.Text("You have no role that may ask Optio in this guild.");

        var earlier = await grants.GetAsync(Context.User.Id, CancellationToken.None);
        var start = earlier is null
            ? "Give Optio a grant for your scheduled queries."
            : $"You gave Optio a grant on <t:{earlier.CreatedAt.ToUnixTimeSeconds()}:f>. A new "
                + "grant replaces it.";
        return SettingsReplies.Text(
            $"{start} Log in through this link in the next "
                + $"{GrantFlow.LinkLifetime.TotalMinutes:0} minutes. Do not share it.\n"
                + grants.Link(Context.User.Id)
        );
    }

    [SubSlashCommand("revoke", "Revoke the grant of Optio for your scheduled queries")]
    public async Task<InteractionMessageProperties> RevokeAsync() =>
        SettingsReplies.Text(
            services.GetService<GrantFlow>() is not { } grants ? NoGrant
            : await grants.RevokeAsync(Context.User.Id, CancellationToken.None)
                ? "Optio deleted your grant. Your scheduled queries do not run until you give a "
                    + "new grant with /optio grant."
            : "You have no grant."
        );

    /// <summary>The access facts of the member from the interaction.</summary>
    private MemberAccess Access() => MemberAccess.Of(Context.User);

    /// <summary>The own schedules of the member. A member in a timeout can also list, view, and
    /// cancel them.</summary>
    [SubSlashCommand("schedules", "Your schedules in this guild")]
    public sealed class ScheduleCommands(IServiceProvider services)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [SubSlashCommand("list", "Your active schedules in this guild")]
        public Task<InteractionMessageProperties> ListAsync() =>
            ReplyAsync(r =>
                r.OwnerListAsync(Context.Interaction.GuildId!.Value, Context.User.Id, default)
            );

        [SubSlashCommand("view", "One of your schedules in full")]
        public Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the schedule")] string id
        ) =>
            ReplyAsync(r =>
                r.OwnerViewAsync(Context.Interaction.GuildId!.Value, Context.User.Id, id, default)
            );

        [SubSlashCommand("cancel", "Cancel one of your schedules")]
        public Task<InteractionMessageProperties> CancelAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the schedule")] string id
        ) =>
            ReplyAsync(r =>
                r.OwnerCancelAsync(Context.Interaction.GuildId!.Value, Context.User.Id, id, default)
            );

        private async Task<InteractionMessageProperties> ReplyAsync(
            Func<ScheduleReplies, Task<string>> work
        ) => SettingsReplies.Text(await ScheduleReplies.ReplyAsync(services, work));
    }

    /// <summary>The memories that the member sees (#270). A member in a timeout can also list,
    /// view, and delete them.</summary>
    [SubSlashCommand("memories", "The memories of Optio that you see in this guild")]
    public sealed class MemoryCommands(IServiceProvider services)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [SubSlashCommand("list", "The memories that you see in this guild")]
        public Task<InteractionMessageProperties> ListAsync() =>
            ReplyAsync(r => r.OwnerListAsync(Guild, Context.User.Id, Access, default));

        [SubSlashCommand("view", "A memory in full")]
        public Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the memory")] string id
        ) => ReplyAsync(r => r.OwnerViewAsync(Guild, Context.User.Id, Access, id, default));

        [SubSlashCommand("delete", "Delete a memory that you can change")]
        public Task<InteractionMessageProperties> DeleteAsync(
            [SlashCommandParameter(Name = "id", Description = "The ID of the memory")] string id
        ) => ReplyAsync(r => r.OwnerDeleteAsync(Guild, Context.User.Id, Access, id, default));

        private ulong Guild => Context.Interaction.GuildId!.Value;

        private MemberAccess Access => MemberAccess.Of(Context.User);

        private async Task<InteractionMessageProperties> ReplyAsync(
            Func<MemoryReplies, Task<string>> work
        ) => SettingsReplies.Text(await MemoryReplies.ReplyAsync(services, work));
    }
}
