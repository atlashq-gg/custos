using System.ComponentModel;
using System.Globalization;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Custos.Server.Mcp;

/// <summary>One group of the production. Only the members of the key have a value. An item
/// that the factory version does not know has <paramref name="ItemIndex"/> instead of
/// <paramref name="Item"/>. A member row without <paramref name="UserId"/> counts the uploads
/// without a Discord user.</summary>
public sealed record ProductionEntry(
    string? Category,
    ItemName? Item,
    int? ItemIndex,
    string? UserId,
    string? UserName,
    long Crates,
    int Batches
);

/// <summary>The production in a tool result, with the totals of all rows.</summary>
public sealed record ProductionList(
    int War,
    string Stage,
    string GroupBy,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<string>? Categories,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? MatchedItems,
    IReadOnlyList<ProductionEntry> Rows,
    long Crates,
    int Batches
);

/// <summary>The tool of the production at the factories (issue #289). It calls <see
/// cref="Production"/>, which holds the rules.</summary>
[McpServerToolType]
public sealed class ProductionTools(
    McpCallContext context,
    IServiceProvider services,
    Production production,
    GameCatalog catalog
) : McpTools(context, services)
{
    [McpServerTool(
        Name = "get_production",
        Title = "Get the production",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The crates that the members of the guild queued at the factories in the current war, "
            + "from the batches in their uploads. One row for each item (default), category, or "
            + "member, with the crates and the count of batches, and the totals. A member row has "
            + "the Discord user ID and the name of the user. stage finished (default) counts the "
            + "crates produced: the batches with an estimated end in the period and not after now. "
            + "stage started counts the batches that Custos first saw in the period. Filters: "
            + "items (code name, name, or alias, for example Argenti), categories (for example "
            + "Small Arms or Vehicles), from and to (ISO 8601 times; the default is from the start "
            + "of the war to now)."
    )]
    public Task<CallToolResult> GetProduction(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("Item code names, names, or aliases.")] string[]? items = null,
        [Description("Production categories, for example Small Arms or Vehicles.")]
            string[]? categories = null,
        [Description("finished (default) or started.")] string stage = "finished",
        [Description("The start of the period, an ISO 8601 time.")] string? from = null,
        [Description("The end of the period, an ISO 8601 time.")] string? to = null,
        [Description("item (default), category, or member.")] string group_by = "item",
        CancellationToken cancellationToken = default
    ) => RunAsync("get_production", async () =>
        {
            var names = Clean(categories).Select(ParseCategory).Distinct().ToList();
            var query = new ProductionQuery(
                Clean(items),
                names,
                ParseStage(stage),
                ParseTime(nameof(from), from),
                ParseTime(nameof(to), to),
                ParseGroup(group_by)
            );
            if (query.From > query.To)
                throw new McpException("from must not be after to.");
            var report = await production.GetAsync(Context.GuildId!.Value, query, cancellationToken)
                ?? throw new McpException("No war is current.");
            var users =
                query.GroupBy == ProductionGroup.Member
                    ? await Members.GetAsync(
                        Context.GuildId!.Value,
                        report
                            .Rows.Select(r => r.DiscordUserId)
                            .OfType<long>()
                            .Select(u => (ulong)u),
                        cancellationToken
                    )
                    : null;
            return new ProductionList(
                report.WarNumber,
                stage.ToLowerInvariant(),
                group_by.ToLowerInvariant(),
                report.From,
                report.To,
                names.Count > 0 ? names : null,
                query.Items.Count > 0 ? report.MatchedItems : null,
                [.. report.Rows.Select(r => Entry(r, users))],
                report.Crates,
                report.Batches
            );
        });

    private ProductionEntry Entry(ProductionRow row, IReadOnlyDictionary<ulong, string?>? users) =>
        new(
            row.Category,
            row.CodeName is { } code ? ItemName.From(catalog, code) : null,
            row.Item,
            row.DiscordUserId?.ToString(CultureInfo.InvariantCulture),
            row.DiscordUserId is { } user ? users?[(ulong)user] : null,
            row.Crates,
            row.Batches
        );

    private static ProductionStage ParseStage(string stage) =>
        stage.ToLowerInvariant() switch
        {
            "finished" => ProductionStage.Finished,
            "started" => ProductionStage.Started,
            _ => throw new McpException("stage must be finished or started."),
        };

    private static ProductionGroup ParseGroup(string group) =>
        group.ToLowerInvariant() switch
        {
            "item" => ProductionGroup.Item,
            "category" => ProductionGroup.Category,
            "member" => ProductionGroup.Member,
            _ => throw new McpException("group_by must be item, category, or member."),
        };

    private static string ParseCategory(string category) =>
        Leaderboard.Category(category)
        ?? throw new McpException(
            $"each category must be one of: {string.Join(", ", Leaderboard.Categories)}."
        );

    private static DateTimeOffset? ParseTime(string name, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var time
        )
            ? time
        : throw new McpException($"{name} must be an ISO 8601 time.");

    private static List<string> Clean(string[]? values) =>
        values is null ? [] : [.. values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct()];
}
