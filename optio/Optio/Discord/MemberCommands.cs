using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Optio.Queries;

namespace Optio.Discord;

/// <summary>
/// <c>/optio</c>, the commands of each member. The member facts come from the interaction, so a
/// command needs no request to Discord. The check of the permission is the query access of the
/// guild: a member who cannot ask Optio gets only that answer.
/// </summary>
[SlashCommand(
    "optio",
    "Optio",
    Contexts = [InteractionContextType.Guild],
    IntegrationTypes = [ApplicationIntegrationType.GuildInstall]
)]
public sealed class MemberCommands(UsageReport report)
    : ApplicationCommandModule<ApplicationCommandContext>
{
    [SubSlashCommand("usage", "Your use of Optio in the last hour")]
    public async Task<InteractionMessageProperties> UsageAsync()
    {
        var member = Context.User as GuildInteractionUser;
        var access = new MemberAccess(
            MemberState.Member,
            [.. member?.RoleIds ?? []],
            member?.Permissions.HasFlag(Permissions.Administrator) == true
        );
        return SettingsReplies.Text(
            await report.MemberAsync(
                Context.Interaction.GuildId!.Value,
                Context.User.Id,
                access,
                CancellationToken.None
            )
        );
    }
}
