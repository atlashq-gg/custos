using System.ComponentModel;
using System.Globalization;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Custos.Server.Mcp;

/// <summary>A member who fulfilled queues of a request. A row without <paramref name="UserId"/>
/// counts the uploads without a Discord user.</summary>
public sealed record RequestContributorRow(string? UserId, string? UserName, int Queues);

/// <summary>A production request in a tool result. <paramref name="Change"/> is what a change
/// did: <c>created</c>, <c>updated</c>, <c>fulfilled</c>, or <c>cancelled</c>.</summary>
public sealed record RequestRow(
    string RequestId,
    ItemName Item,
    string Category,
    int? Queues,
    bool Indefinite,
    int QueueCrates,
    int Done,
    int? Rank,
    string State,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string? CreatedByName,
    DateTimeOffset? ClosedAt,
    string? ClosedBy,
    string? ClosedByName,
    IReadOnlyList<RequestContributorRow> Contributors,
    string? Change = null
);

/// <summary>The requests of the current war.</summary>
public sealed record RequestList(
    int War,
    string State,
    string? Member,
    IReadOnlyList<RequestRow> Items
);

/// <summary>The tools of the production requests (issue #290). They call <see
/// cref="ProductionRequests"/>, which holds the rules. A close and a cancel need
/// <c>confirm</c>.</summary>
[McpServerToolType]
public sealed class RequestTools(
    McpCallContext context,
    IServiceProvider services,
    ProductionRequests requests,
    WarRegistry wars,
    GameCatalog catalog
) : McpTools(context, services)
{
    [McpServerTool(
        Name = "get_requests",
        Title = "Get the production requests",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The production requests (MPF orders) of the guild in the current war: goals of full "
            + "queues of one item of the mass production factory (mpf). A full queue is 9 crates, "
            + "or 5 crates of vehicles and structures. An indefinite request has no goal (no "
            + "queues): it counts the queues until a member closes it. Each request has the item, "
            + "the goal, the done queues, the priority rank, the state, who created and closed it, "
            + "and the contributors: the members who fulfilled its queues, with the Discord user "
            + "ID and the name. The open requests come first by rank, then the requests without a "
            + "rank. state: open (default), fulfilled, cancelled, or all. member: only the "
            + "requests that the member fulfilled queues of."
    )]
    public Task<CallToolResult> GetRequests(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("open (default), fulfilled, cancelled, or all.")] string state = "open",
        [Description("The Discord user ID of a member.")] string? member = null,
        CancellationToken cancellationToken = default
    ) => RunAsync("get_requests", async () =>
        {
            var filter = ParseState(state);
            var memberId = member is null ? (ulong?)null : ParseMember(member);
            var war = await wars.CurrentAsync(cancellationToken)
                ?? throw new McpException("No war is current.");
            var found = await requests.ListAsync(Guild, filter, memberId, cancellationToken) ?? [];
            return new RequestList(
                war.WarNumber,
                state.ToLowerInvariant(),
                member,
                await RowsAsync(found, cancellationToken)
            );
        });

    [McpServerTool(
        Name = "set_request",
        Title = "Set a production request",
        ReadOnly = false,
        Idempotent = true,
        Destructive = false,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Create a production request of the guild for the current war: a goal of full queues of "
            + "one item of the mass production factory (mpf). Without queues, the request is "
            + "indefinite: it counts the queues and has no goal. When the item has an open "
            + "request, this sets its goal and its rank instead: without queues, it becomes "
            + "indefinite, and "
            + "without rank, it has no rank. A goal at or below the done queues fulfils the "
            + "request. The full queues that the members upload count by themselves."
    )]
    public Task<CallToolResult> SetRequest(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The item: a code name, a name, or a part of one.")] string item,
        [Description("The goal: the count of full queues, 1 or more. Absent: no goal.")]
            int? queues = null,
        [Description("The priority rank, 1 or more. 1 comes first.")] int? rank = null,
        CancellationToken cancellationToken = default
    ) => RunAsync("set_request", async () =>
        {
            var outcome = Value(
                await requests.SetAsync(Guild, item, queues, rank, Actor, cancellationToken)
            );
            return await RowAsync(outcome, cancellationToken);
        });

    [McpServerTool(
        Name = "close_request",
        Title = "Close a production request",
        ReadOnly = false,
        Idempotent = false,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Close an open production request of the guild as fulfilled: its goal becomes the done "
            + "queues. This ends an indefinite request, or a request that needs no more queues. A "
            + "request without done queues cannot close: cancel it. It needs confirm."
    )]
    public Task<CallToolResult> CloseRequest(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the request, from get_requests.")] string request_id,
        [Description("True after the user accepts the close.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => EndAsync("close_request", request_id, confirm, requests.CloseAsync, cancellationToken);

    [McpServerTool(
        Name = "cancel_request",
        Title = "Cancel a production request",
        ReadOnly = false,
        Idempotent = false,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Cancel an open production request of the guild. The queues that counted stay. It needs "
            + "confirm."
    )]
    public Task<CallToolResult> CancelRequest(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the request, from get_requests.")] string request_id,
        [Description("True after the user accepts the cancel.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => EndAsync("cancel_request", request_id, confirm, requests.CancelAsync, cancellationToken);

    /// <summary>Closes or cancels a request, after the user accepts it.</summary>
    private Task<CallToolResult> EndAsync(
        string tool,
        string requestId,
        bool confirm,
        Func<long, Guid, TargetActor, CancellationToken, Task<TargetResult<RequestOutcome>>> end,
        CancellationToken cancellationToken
    ) => RunAsync(tool, async () =>
        {
            if (!Guid.TryParse(requestId, out var id))
                throw new McpException(ProductionRequests.NoRequest);
            if (!confirm)
                throw new McpException("This needs confirm true after the user accepts it.");
            var outcome = Value(await end(Guild, id, Actor, cancellationToken));
            return await RowAsync(outcome, cancellationToken);
        });

    private long Guild => (long)Context.GuildId!.Value;

    private TargetActor Actor => new(Context.CallerId!.Value, "mcp");

    private async Task<RequestRow> RowAsync(RequestOutcome outcome, CancellationToken token) =>
        (await RowsAsync([outcome.Request], token))[0] with
        {
            Change = outcome.Change.ToString().ToLowerInvariant(),
        };

    private async Task<List<RequestRow>> RowsAsync(
        IReadOnlyList<RequestRecord> found,
        CancellationToken token
    )
    {
        var ids = found
            .SelectMany(r =>
                r.Contributors.Select(c => c.DiscordUserId).Append(r.CreatedBy).Append(r.ClosedBy)
            )
            .OfType<ulong>();
        var names = await Members.GetAsync(Context.GuildId!.Value, ids, token);
        string? Name(ulong? id) => id is { } value ? names.GetValueOrDefault(value) : null;
        return
        [
            .. found.Select(r => new RequestRow(
                r.RequestId.ToString(),
                ItemName.From(catalog, r.CodeName),
                r.Category,
                r.Queues,
                r.Indefinite,
                r.QueueCrates,
                r.Done,
                r.Rank,
                ProductionRequests.Name(r.State),
                r.CreatedAt,
                Id(r.CreatedBy),
                Name(r.CreatedBy),
                r.ClosedAt,
                r.ClosedBy is { } by ? Id(by) : null,
                Name(r.ClosedBy),
                [
                    .. r.Contributors.Select(c => new RequestContributorRow(
                        c.DiscordUserId is { } id ? Id(id) : null,
                        Name(c.DiscordUserId),
                        c.Queues
                    )),
                ]
            )),
        ];
    }

    private static RequestState? ParseState(string state) =>
        state.ToLowerInvariant() switch
        {
            "open" => RequestState.Open,
            "fulfilled" => RequestState.Fulfilled,
            "cancelled" => RequestState.Cancelled,
            "all" => null,
            _ => throw new McpException("state must be open, fulfilled, cancelled, or all."),
        };

    private static ulong ParseMember(string member) =>
        ulong.TryParse(member, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new McpException("member must be a Discord user ID.");

    private static T Value<T>(TargetResult<T> result)
        where T : class => result.Value ?? throw new McpException(result.Refusal!);

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
