using System.Text.Json.Nodes;
using Custos.Server.Endpoints;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Stockpiles;

/// <summary>A stockpile. <see cref="Name"/> is <c>null</c> for the public stockpile.</summary>
public sealed record StockpileContent(string? Name, IReadOnlyList<StockpileEntryContent> Entries);

/// <summary>One entry of a stockpile. <see cref="Category"/> is for example
/// <c>item_crate</c>.</summary>
public sealed record StockpileEntryContent(string Category, string CodeName, int Quantity);

/// <summary>
/// The stockpiles of each pin: the public stockpile and the reserve stockpiles. It keeps the
/// current entries and one history row for each change, gives the summaries for the upload result,
/// and publishes <see cref="StockpileEvents.Type"/> when the server has a broker.
/// </summary>
internal sealed class StockpileWorkflow(CustosDbContext db, StockpileEvents? events = null)
    : PinWorkflow<IReadOnlyList<StockpileContent>>
{
    public const string StockpileInfo = "StockpileInfo";
    public const string ReserveStockpiles = "ReserveStockpileInfoList";

    private readonly List<StockpileSummary> _summaries = [];
    private readonly List<StockpileDiff> _diffs = [];
    private Dictionary<Guid, Stockpile> _stockpiles = [];

    public override string Name => "stockpiles";

    public override IReadOnlyCollection<string> ClaimedMembers =>
        [StockpileInfo, ReserveStockpiles];

    public override IReadOnlyList<Type> HistoryEntities => [typeof(StockpileChange)];

    /// <summary>The stockpiles of the upload result, in the order of the pins.</summary>
    public IReadOnlyList<StockpileSummary> Summaries => _summaries;

    public override IReadOnlyList<StockpileContent>? Read(PinnedItem item) =>
        StockpileReader.Stockpiles(item.Details) is { Count: > 0 } stockpiles ? stockpiles : null;

    public override async Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    ) =>
        _stockpiles = await db
            .Stockpiles.Where(s =>
                s.GuildId == upload.GuildId
                && s.WarId == upload.WarId
                && structureIds.Contains(s.StructureId)
            )
            .ToDictionaryAsync(s => s.StockpileId, cancellationToken);

    public override async Task ObserveAsync(
        PinContext context,
        IReadOnlyList<StockpileContent> content,
        CancellationToken cancellationToken
    )
    {
        foreach (var stockpileContent in content)
        {
            var stockpileId = EntityIds.Stockpile(context.StructureId, stockpileContent.Name);
            var stockpile = _stockpiles.GetValueOrDefault(stockpileId);

            // Each structure has a public stockpile, but most are empty. Keep one only when it has
            // entries.
            if (
                stockpile is null
                && stockpileContent.Name is null
                && stockpileContent.Entries.Count == 0
            )
            {
                continue;
            }

            var diff = await ObserveStockpileAsync(
                context,
                stockpile,
                stockpileId,
                stockpileContent,
                cancellationToken
            );
            if (diff is not null)
                _diffs.Add(diff);
            _summaries.Add(
                new StockpileSummary(
                    stockpileContent.Name ?? "Public",
                    $"{context.Item.CodeName}, {context.Item.Region}",
                    stockpileContent.Entries.Count
                )
            );
        }
    }

    public override async Task PublishAsync(Upload upload, CancellationToken cancellationToken)
    {
        if (events is not null && _diffs.Count > 0)
            await events.PublishAsync(upload, _diffs, cancellationToken);
    }

    /// <summary>Gives the change for the events, or null when the stockpile did not
    /// change.</summary>
    private async Task<StockpileDiff?> ObserveStockpileAsync(
        PinContext context,
        Stockpile? stockpile,
        Guid stockpileId,
        StockpileContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, seenAt) = (context.Upload, context.SeenAt);
        var entries = EntriesJson(content.Entries);
        var hash = Observations.Hash(entries);

        var observation = Observations.Compare(
            stockpile?.LastSeenAt,
            stockpile?.ContentHash,
            seenAt,
            hash
        );
        if (observation == Observation.Stale)
            return null;

        // Each stockpile that the upload makes newer gives the uploader one point.
        upload.StockpilesRefreshed++;
        if (observation == Observation.Seen)
        {
            stockpile!.LastSeenAt = seenAt;
            await db
                .StockpileChanges.Where(c =>
                    c.GuildId == upload.GuildId
                    && c.WarId == upload.WarId
                    && c.StockpileId == stockpileId
                    && c.ObservedAt == stockpile.ObservedAt
                )
                .ExecuteUpdateAsync(
                    c => c.SetProperty(x => x.LastSeenAt, seenAt),
                    cancellationToken
                );
            return null;
        }

        Dictionary<EntryKey, int>? before = null;
        if (stockpile is null)
        {
            db.Stockpiles.Add(
                new Stockpile
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StockpileId = stockpileId,
                    StructureId = context.StructureId,
                    Name = content.Name,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            stockpile.ObservedAt = stockpile.LastSeenAt = seenAt;
            stockpile.ContentHash = hash;
            var current = db.StockpileEntries.Where(e =>
                e.GuildId == upload.GuildId
                && e.WarId == upload.WarId
                && e.StockpileId == stockpileId
            );
            before = await current
                .AsNoTracking()
                .ToDictionaryAsync(
                    e => new EntryKey(e.Category, e.CodeName),
                    e => e.Quantity,
                    cancellationToken
                );
            await current.ExecuteDeleteAsync(cancellationToken);
        }

        db.StockpileEntries.AddRange(
            content.Entries.Select(e => new StockpileEntry
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StockpileId = stockpileId,
                Category = e.Category,
                CodeName = e.CodeName,
                Quantity = e.Quantity,
            })
        );
        db.StockpileChanges.Add(
            new StockpileChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StockpileId = stockpileId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Entries = entries,
            }
        );

        Dictionary<EntryKey, int> after = [];
        foreach (var entry in content.Entries)
            after[new EntryKey(entry.Category, entry.CodeName)] = entry.Quantity;
        return new StockpileDiff(
            stockpileId,
            context.StructureId,
            content.Name,
            before,
            after,
            seenAt
        );
    }

    /// <summary>The entries by category and code name, in ordinal order, for example
    /// <c>{"item_crate":{"RifleC":20}}</c>.</summary>
    private static string EntriesJson(IEnumerable<StockpileEntryContent> entries)
    {
        var json = new JsonObject();
        foreach (
            var category in entries
                .GroupBy(e => e.Category)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
        )
        {
            var codes = new JsonObject();
            foreach (var entry in category.OrderBy(e => e.CodeName, StringComparer.Ordinal))
                codes[entry.CodeName] = entry.Quantity;
            json[category.Key] = codes;
        }

        return json.ToJsonString();
    }
}

/// <summary>Reads the stockpiles in the details of a pin. Other workflows can use it too, for
/// example to count the supplies in a stockpile.</summary>
internal static class StockpileReader
{
    /// <summary>The category of the loose items, which are not in crates.</summary>
    public const string LooseItems = "item";

    /// <summary>The members of <c>MapDetailStockpileInfo</c> and their categories.</summary>
    private static readonly (string Member, string Category)[] Categories =
    [
        ("Items", LooseItems),
        ("ItemCrates", "item_crate"),
        ("Vehicles", "vehicle"),
        ("VehicleCrates", "vehicle_crate"),
        ("Structures", "structure"),
        ("StructureCrates", "structure_crate"),
    ];

    /// <summary>The public stockpile first, then the reserve stockpiles.</summary>
    /// <exception cref="GvasFormatException">A stockpile is invalid.</exception>
    public static IReadOnlyList<StockpileContent> Stockpiles(JsonObject details)
    {
        List<StockpileContent> stockpiles = [];
        if (details[StockpileWorkflow.StockpileInfo] is JsonObject publicStockpile)
            stockpiles.Add(new StockpileContent(null, Entries(publicStockpile)));
        foreach (
            var reserve in details[StockpileWorkflow.ReserveStockpiles] as JsonArray
                ?? new JsonArray()
        )
        {
            var info = PinJson.Required<JsonObject>(reserve, "the reserve stockpile");
            stockpiles.Add(
                new StockpileContent(
                    PinJson.Value<string>(info, "StockpileName"),
                    Entries(info[StockpileWorkflow.StockpileInfo] as JsonObject ?? new JsonObject())
                )
            );
        }

        return stockpiles;
    }

    /// <summary>The entries of a stockpile. The server sums two entries with the same code
    /// name.</summary>
    /// <exception cref="GvasFormatException">An entry is invalid.</exception>
    public static IReadOnlyList<StockpileEntryContent> Entries(JsonObject info) =>
        [
            .. Categories.SelectMany(c =>
                (info[c.Member] as JsonArray ?? new JsonArray())
                    .Select(entry => PinJson.Required<JsonObject>(entry, "the stockpile entry"))
                    .GroupBy(
                        entry => PinJson.Value<string>(entry, "CodeName"),
                        StringComparer.Ordinal
                    )
                    .Select(g => new StockpileEntryContent(
                        c.Category,
                        g.Key,
                        g.Sum(entry => PinJson.Value<int>(entry, "Quantity"))
                    ))
            ),
        ];
}
