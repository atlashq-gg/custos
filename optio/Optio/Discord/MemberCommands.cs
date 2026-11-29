using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Optio.Grants;
using Optio.Queries;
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
    private MemberAccess Access()
    {
        var member = Context.User as GuildInteractionUser;
        return new MemberAccess(
            MemberState.Member,
            [.. member?.RoleIds ?? []],
            member?.Permissions.HasFlag(Permissions.Administrator) == true
        );
    }
}
