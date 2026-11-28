using System.Globalization;
using Microsoft.Extensions.Options;
using NetCord;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using Optio.Queries;
using Optio.Storage;

namespace Optio.Discord;

/// <summary>
/// <c>/optioctl</c>, the commands of the operators of Optio. Optio registers it only in the
/// operator guild (<see cref="OptioOptions.OperatorGuildId"/>). Each handler has the
/// precondition <see cref="RequireOperatorAttribute"/>.
/// </summary>
[SlashCommand(
    Name,
    "Optio operation",
    Contexts = [InteractionContextType.Guild],
    IntegrationTypes = [ApplicationIntegrationType.GuildInstall]
)]
public sealed class OperatorCommands(UsageReport report)
    : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string Name = "optioctl";

    [RequireOperator]
    [SubSlashCommand("usage", "The use of Optio in the last hour: all guilds, a guild, a user")]
    public async Task<InteractionMessageProperties> UsageAsync(
        [SlashCommandParameter(Name = "guild_id", Description = "The ID of a guild")]
            string? guildId = null,
        [SlashCommandParameter(Name = "user_id", Description = "The ID of a user")]
            string? userId = null
    )
    {
        ulong? guild = guildId is null ? null : Id(guildId);
        ulong? user = userId is null ? null : Id(userId);
        if (guildId is not null && guild is null)
            return SettingsReplies.Text($"{guildId} is not a Discord ID.");
        if (userId is not null && user is null)
            return SettingsReplies.Text($"{userId} is not a Discord ID.");
        return SettingsReplies.Text(
            await report.OperatorAsync(guild, user, CancellationToken.None)
        );
    }

    /// <summary>A Discord ID from an option. A Discord integer option stops at 2^53, so the ID is
    /// a string.</summary>
    internal static ulong? Id(string text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;

    [SubSlashCommand("limit", "The tokens in one hour for a guild or a user")]
    public sealed class LimitCommands(OperatorLimitStore store)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireOperator]
        [SubSlashCommand("guild", "Set the pool of a guild: the tokens of all its members")]
        public Task<InteractionMessageProperties> GuildAsync(
            [SlashCommandParameter(Name = "guild_id", Description = "The ID of the guild")]
                string guildId,
            [SlashCommandParameter(
                Name = "tokens",
                Description = "The tokens in one hour. No value sets the default.",
                MinValue = 1
            )]
                long? tokens = null
        ) => SetAsync(OperatorScope.Guild, guildId, tokens);

        [RequireOperator]
        [SubSlashCommand("user", "Set the cap of a user: the tokens of the user in all guilds")]
        public Task<InteractionMessageProperties> UserAsync(
            [SlashCommandParameter(Name = "user_id", Description = "The ID of the user")]
                string userId,
            [SlashCommandParameter(
                Name = "tokens",
                Description = "The tokens in one hour. No value sets the default.",
                MinValue = 1
            )]
                long? tokens = null
        ) => SetAsync(OperatorScope.User, userId, tokens);

        private async Task<InteractionMessageProperties> SetAsync(
            OperatorScope scope,
            string id,
            long? tokens
        )
        {
            if (Id(id) is not { } target)
                return SettingsReplies.Text($"{id} is not a Discord ID.");

            await store.SetAsync(scope, target, tokens, Context.User.Id, CancellationToken.None);
            var limit =
                scope == OperatorScope.Guild ? $"pool of guild {target}" : $"cap of <@{target}>";
            return SettingsReplies.Text(
                tokens is { } value
                    ? $"The {limit} is {value.ToString("N0", CultureInfo.InvariantCulture)} "
                        + "tokens in one hour."
                    : $"The {limit} is the default of the configuration."
            );
        }
    }
}

/// <summary>Only a member of the operator guild with an operator role
/// (<see cref="OptioOptions.OperatorRoleIds"/>) can use the command.</summary>
public sealed class RequireOperatorAttribute : PreconditionAttribute<ApplicationCommandContext>
{
    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(
        ApplicationCommandContext context,
        IServiceProvider? serviceProvider
    )
    {
        var options = serviceProvider!.GetRequiredService<IOptions<OptioOptions>>().Value;
        var isOperator = IsOperator(
            options,
            context.Interaction.GuildId,
            (context.User as GuildInteractionUser)?.RoleIds ?? []
        );
        return ValueTask.FromResult<PreconditionResult>(
            isOperator
                ? PreconditionResult.Success
                : PreconditionResult.Fail("Only an operator of Optio can use this command.")
        );
    }

    /// <summary>True in the operator guild for a member with an operator role.</summary>
    internal static bool IsOperator(OptioOptions options, ulong? guild, IEnumerable<ulong> roles) =>
        guild is { } id
        && (long)id == options.OperatorGuildId
        && roles.Any(role => options.OperatorRoleIds.Contains((long)role));
}
