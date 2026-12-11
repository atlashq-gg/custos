using System.Globalization;
using Custos.Server.Catalog;
using Custos.Server.Pins.Factories;
using Custos.Server.Storage;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Discord;

/// <summary>The states of the requests that <c>/custos requests view</c> shows.</summary>
public enum RequestFilter
{
    Open,
    Fulfilled,
    Cancelled,
    All,
}

public sealed partial class CustosCommands
{
    public const string ItemOption = "item";
    public const string RequestOption = "request";

    /// <summary>
    /// <c>/custos requests</c>: the production requests of the current war (issue #290). A change
    /// needs the access <c>targets</c>, and a view needs the access <c>read</c>. Each reply is
    /// ephemeral, and the mentions do not notify.
    /// </summary>
    [SubSlashCommand("requests", "The production requests of the Mass Production Factory")]
    public sealed class RequestCommands(ProductionRequests requests, GameCatalog catalog)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("view", "Show the requests and the members who fulfilled them")]
        public async Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = "state", Description = "Open (default), or another")]
                RequestFilter state = RequestFilter.Open,
            [SlashCommandParameter(
                Name = "member",
                Description = "Only the requests that the member fulfilled queues of"
            )]
                User? member = null
        )
        {
            var found = await requests.ListAsync(
                Guild,
                state == RequestFilter.All ? null : Enum.Parse<RequestState>($"{state}"),
                member?.Id,
                default
            );
            return TargetReplies.Text(
                found is null
                    ? NoWar
                    : RequestReplies.View(RequestReplies.Title(state), found, catalog)
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("set", "Request full queues of an item, or change its open request")]
        public async Task<InteractionMessageProperties> SetAsync(
            [SlashCommandParameter(
                Name = ItemOption,
                Description = "The item of the Mass Production Factory",
                AutocompleteProviderType = typeof(RequestItemAutocomplete)
            )]
                string item,
            [SlashCommandParameter(
                Name = "queues",
                Description = "The goal in full queues (9 crates, 5 of vehicles). "
                    + "Without it, no limit.",
                MinValue = 1
            )]
                int? queues = null,
            [SlashCommandParameter(
                Name = "rank",
                Description = "The priority rank, 1 first. Without it, no rank.",
                MinValue = 1
            )]
                int? rank = null
        )
        {
            var result = await requests.SetAsync(Guild, item, queues, rank, Actor, default);
            return TargetReplies.Text(
                result.Value is { } outcome
                    ? RequestReplies.Changed(outcome, catalog)
                    : $"The server did not change the request. {result.Refusal}"
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("close", "Close an open request as fulfilled at its done queues")]
        public Task<InteractionMessageProperties> CloseAsync(
            [SlashCommandParameter(
                Name = RequestOption,
                Description = "The open request",
                AutocompleteProviderType = typeof(RequestAutocomplete)
            )]
                string request
        ) => EndAsync(request, requests.CloseAsync, "close");

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("cancel", "Cancel an open request. The queues that counted stay.")]
        public Task<InteractionMessageProperties> CancelAsync(
            [SlashCommandParameter(
                Name = RequestOption,
                Description = "The open request",
                AutocompleteProviderType = typeof(RequestAutocomplete)
            )]
                string request
        ) => EndAsync(request, requests.CancelAsync, "cancel");

        private async Task<InteractionMessageProperties> EndAsync(
            string request,
            Func<
                long,
                Guid,
                TargetActor,
                CancellationToken,
                Task<TargetResult<RequestOutcome>>
            > end,
            string verb
        )
        {
            if (!Guid.TryParse(request, out var requestId))
                return TargetReplies.Text(NoRequest);
            var result = await end(Guild, requestId, Actor, default);
            return TargetReplies.Text(
                result.Value is { } outcome
                    ? RequestReplies.Changed(outcome, catalog)
                    : $"The server did not {verb} the request. {result.Refusal}"
            );
        }

        private long Guild => (long)Context.Interaction.GuildId!.Value;

        private TargetActor Actor => new(Context.User.Id, "discord");

        private const string NoWar = "No war is current.";
        private const string NoRequest = "The guild has no request with this ID.";
    }
}

/// <summary>The texts of the production requests in Discord. Each member is a mention.</summary>
internal static class RequestReplies
{
    public static string Title(RequestFilter state) =>
        state == RequestFilter.All
            ? "The production requests of the current war."
            : $"The {state.ToString().ToLowerInvariant()} production requests of the current war.";

    /// <summary>The title, then one line for each request.</summary>
    public static string View(
        string title,
        IReadOnlyList<RequestRecord> found,
        GameCatalog catalog
    ) =>
        found.Count == 0
            ? $"{title}\nNo requests."
            : TargetReplies.Lines(title, found.Select(r => Line(r, catalog)));

    /// <summary>One request, for example <c>Rifle (Small Arms): 2/3 queues, rank 1, open. By
    /// @Alpha 2, @Bravo 1.</c> An indefinite request gives <c>2 queues, no limit</c>.</summary>
    public static string Line(RequestRecord request, GameCatalog catalog)
    {
        var rank = request.Rank is { } r ? $", rank {Number(r)}" : "";
        var contributors = request.Contributors.Select(c =>
            $"{(c.DiscordUserId is { } id ? $"<@{Number(id)}>" : "unknown")} {Number(c.Queues)}"
        );
        var limit = request.Queues is null ? ", no limit" : "";
        return $"{Name(request, catalog)} ({request.Category}): {request.Progress}{limit}{rank}, "
            + ProductionRequests.Name(request.State)
            + (request.Contributors.Count > 0 ? $". By {string.Join(", ", contributors)}." : ".");
    }

    /// <summary>The reply to a change.</summary>
    public static string Changed(RequestOutcome outcome, GameCatalog catalog)
    {
        var request = outcome.Request;
        var name = Name(request, catalog);
        return outcome.Change switch
        {
            RequestChange.Created => $"The server created the request {name}: "
                + (
                    request.Queues is { } goal
                        ? $"{Number(goal)} queues of {Number(request.QueueCrates)} crates"
                        : $"queues of {Number(request.QueueCrates)} crates, no limit"
                )
                + (request.Rank is { } r ? $", rank {Number(r)}." : "."),
            RequestChange.Fulfilled => $"The request {name} is fulfilled: {request.Progress}.",
            RequestChange.Cancelled =>
                $"The server cancelled the request {name} at {request.Progress}.",
            _ => $"The server changed the request {name}: {request.Progress}"
                + (request.Queues is null ? ", no limit" : "")
                + (request.Rank is { } rank ? $", rank {Number(rank)}." : ", no rank."),
        };
    }

    private static string Name(RequestRecord request, GameCatalog catalog) =>
        catalog.DisplayName(request.CodeName);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Number(ulong value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Completes the option <c>item</c> with the items of the Mass Production Factory, by display
/// name and category. A member without the access <c>targets</c> gets no choices.
/// </summary>
public sealed class RequestItemAutocomplete(GameCatalog catalog, GuildSettingsStore settings)
    : IAutocompleteProvider<AutocompleteInteractionContext>
{
    public async ValueTask<IEnumerable<ApplicationCommandOptionChoiceProperties>?> GetChoicesAsync(
        ApplicationCommandInteractionDataOption option,
        AutocompleteInteractionContext context
    )
    {
        if (!await InteractionAccess.HasAsync(context.Interaction, GuildAccess.Targets, settings))
            return [];

        var items = FactoryVersions.MassProductionVersion.Categories.SelectMany(c =>
            c.Items.Select(i => ($"{catalog.DisplayName(i)} ({c.Name})", i))
        );
        return Choices.Of(items, option.Value);
    }
}

/// <summary>
/// Completes the option <c>request</c> with the open requests of the current war. A member
/// without the access <c>targets</c> gets no choices.
/// </summary>
public sealed class RequestAutocomplete(
    ProductionRequests requests,
    GameCatalog catalog,
    GuildSettingsStore settings
) : IAutocompleteProvider<AutocompleteInteractionContext>
{
    public async ValueTask<IEnumerable<ApplicationCommandOptionChoiceProperties>?> GetChoicesAsync(
        ApplicationCommandInteractionDataOption option,
        AutocompleteInteractionContext context
    )
    {
        if (
            context.Interaction.GuildId is not { } guildId
            || !await InteractionAccess.HasAsync(context.Interaction, GuildAccess.Targets, settings)
        )
        {
            return [];
        }

        var open = await requests.ListAsync((long)guildId, RequestState.Open, null, default) ?? [];
        return Choices.Of(
            open.Select(r =>
                ($"{catalog.DisplayName(r.CodeName)}: {r.Progress}", r.RequestId.ToString())
            ),
            option.Value
        );
    }
}
