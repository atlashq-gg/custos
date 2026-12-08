using Custos.Server.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Storage;

/// <summary>The time of an order that a production query counts.</summary>
public enum ProductionStage
{
    /// <summary>The estimate of the end (<see cref="FactoryOrder.FinishedAt"/>).</summary>
    Finished,

    /// <summary>The first sighting (<see cref="FactoryOrder.StartedAt"/>).</summary>
    Started,
}

/// <summary>The key of the rows of a production query.</summary>
public enum ProductionGroup
{
    Item,
    Category,
    Member,
}

/// <summary>A production query. <paramref name="Items"/> holds item filters as for
/// <c>find_items</c>, <paramref name="Categories"/> names of <see
/// cref="Leaderboard.Categories"/>. Without <paramref name="From"/>, the period starts with the
/// war. Without <paramref name="To"/>, or with a later time, it ends now.</summary>
public sealed record ProductionQuery(
    IReadOnlyList<string> Items,
    IReadOnlyList<string> Categories,
    ProductionStage Stage,
    DateTimeOffset? From,
    DateTimeOffset? To,
    ProductionGroup GroupBy
);

/// <summary>One group of a production query. Only the members of the key have a value:
/// <paramref name="Category"/> and <paramref name="CodeName"/> (null when the factory version
/// does not know the item, then <paramref name="Item"/> is its position), or <paramref
/// name="DiscordUserId"/> (null for uploads without a Discord user).</summary>
public sealed record ProductionRow(
    string? Category,
    string? CodeName,
    short? Item,
    long? DiscordUserId,
    long Crates,
    int Orders
);

/// <summary>The groups of a production query, with the totals. <paramref name="MatchedItems"/>
/// gives the code names that each item filter matched.</summary>
public sealed record ProductionReport(
    int WarNumber,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyDictionary<string, IReadOnlyList<string>> MatchedItems,
    IReadOnlyList<ProductionRow> Rows,
    long Crates,
    int Orders
);

/// <summary>
/// The production of a guild in the current war (issue #289): the crates of the factory orders
/// (<see cref="FactoryOrder"/>) in a period, by item, category, or member. An order is the items
/// of one player in one category at one factory with one first sighting. The end of an order is
/// an estimate, so an order counts as finished only when the estimate is not after now.
/// </summary>
public sealed class Production(
    CustosDbContext db,
    WarRegistry wars,
    GameCatalog catalog,
    TimeProvider time
)
{
    /// <summary>The report, or <c>null</c> when no war is current.</summary>
    public async Task<ProductionReport?> GetAsync(
        ulong guildId,
        ProductionQuery query,
        CancellationToken cancellationToken
    )
    {
        if (await wars.CurrentAsync(cancellationToken) is not { } war)
            return null;

        var now = time.GetUtcNow();
        var from = query.From ?? war.StartedAt;
        var to = query.To is { } end && end < now ? end : now;
        var id = (long)guildId;
        var categories = query.Categories.ToArray();
        var orders = db
            .FactoryOrders.AsNoTracking()
            .Where(o =>
                o.GuildId == id
                && o.WarId == war.WarId
                && (categories.Length == 0 || categories.Contains(o.Category))
            );
        orders =
            query.Stage == ProductionStage.Started
                ? orders.Where(o => o.StartedAt >= from && o.StartedAt <= to)
                : orders.Where(o => o.FinishedAt >= from && o.FinishedAt <= to);
        var rows = await orders.ToListAsync(cancellationToken);

        var matched = new Dictionary<string, IReadOnlyList<string>>();
        if (query.Items.Count > 0)
        {
            var known = rows.Select(o => o.CodeName).OfType<string>().Distinct().ToList();
            foreach (var value in query.Items)
            {
                matched[value] =
                [
                    .. catalog
                        .Match(value)
                        .Concat(
                            known.Where(c => c.Contains(value, StringComparison.OrdinalIgnoreCase))
                        )
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order(StringComparer.Ordinal),
                ];
            }
            var codes = matched
                .Values.SelectMany(c => c)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            rows = [.. rows.Where(o => o.CodeName is not null && codes.Contains(o.CodeName))];
        }

        var groups = query.GroupBy switch
        {
            ProductionGroup.Category => rows.GroupBy(o => new Key(o.Category, null, null, null)),
            ProductionGroup.Member => rows.GroupBy(o => new Key(null, null, null, o.DiscordUserId)),
            _ => rows.GroupBy(o => new Key(
                o.Category,
                o.CodeName,
                o.CodeName is null ? o.Item : null,
                null
            )),
        };
        return new ProductionReport(
            war.WarNumber,
            from,
            to,
            matched,
            [
                .. groups
                    .Select(g => new ProductionRow(
                        g.Key.Category,
                        g.Key.CodeName,
                        g.Key.Item,
                        g.Key.DiscordUserId,
                        g.Sum(o => (long)o.Crates),
                        CountOrders(g)
                    ))
                    .OrderByDescending(r => r.Crates)
                    .ThenBy(r => r.Category, StringComparer.Ordinal)
                    .ThenBy(r => r.CodeName, StringComparer.Ordinal)
                    .ThenBy(r => r.Item)
                    .ThenBy(r => r.DiscordUserId),
            ],
            rows.Sum(o => (long)o.Crates),
            CountOrders(rows)
        );
    }

    private static int CountOrders(IEnumerable<FactoryOrder> rows) =>
        rows.Select(o => (o.StructureId, o.UserId, o.Category, o.StartedAt)).Distinct().Count();

    private sealed record Key(string? Category, string? CodeName, short? Item, long? DiscordUserId);
}
