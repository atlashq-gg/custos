using Custos.Server.Catalog;
using Custos.Server.Storage;
using static Custos.Server.Events.EventText;

namespace Custos.Server.Events;

/// <summary>The total of an entry with a minimum target.</summary>
internal sealed record StockLevel(
    string CodeName,
    bool Crated,
    string Name,
    int Total,
    int Minimum
);

/// <summary>An event of the levels of a stockpile: its type, its text, the entries below the
/// minimum, and the entries that went back to the minimum.</summary>
internal sealed record LevelChange(
    string Type,
    string Text,
    IReadOnlyList<StockLevel> Low,
    IReadOnlyList<StockLevel> Restocked
);

/// <summary>
/// The text of a change of the levels of a stockpile (issue #168). An entry is low when it has a
/// minimum and its total is below it. An entry that the stockpile does not hold has the total 0.
/// When one or more entries become low, the event is <see cref="LowType"/>, and its text lists all
/// low entries, the new ones first:
/// <code>
/// Fort Barley Seaport, Main: below the minimum
/// Rifle crates (30/40, low!)
/// </code>
/// Else, when one or more entries go back to the minimum, the event is <see
/// cref="RestockedType"/>. Its text lists those entries, then the entries that are still low.
/// </summary>
internal static class LevelText
{
    public const string LowType = "stockpile.low";
    public const string RestockedType = "stockpile.restocked";

    /// <summary>The event for the change from <paramref name="before"/> to
    /// <paramref name="after"/>, or <c>null</c>. A new stockpile has no <paramref name="before"/>
    /// and gives no event. The text has at most <paramref name="maxLines"/> entry lines and
    /// <paramref name="maxLength"/> characters.</summary>
    public static LevelChange? Make(
        string structureLabel,
        string stockpileName,
        IReadOnlyDictionary<EntryKey, int>? before,
        IReadOnlyDictionary<EntryKey, int> after,
        IReadOnlyList<TargetEntry> targets,
        GameCatalog catalog,
        int maxLines,
        int maxLength
    )
    {
        if (before is null)
            return null;

        var levels = targets
            .Where(t => t.Minimum is not null)
            .Select(t =>
                (
                    Target: t,
                    WasLow: Total(before, t) < t.Minimum,
                    Level: new StockLevel(
                        t.CodeName,
                        t.Crated,
                        ItemName(t.CodeName, t.Crated, catalog),
                        Total(after, t),
                        t.Minimum!.Value
                    )
                )
            )
            .OrderBy(l => l.Target.Priority ?? int.MaxValue)
            .ThenBy(l => l.Level.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        List<StockLevel> low =
        [
            .. levels
                .Where(l => l.Level.Total < l.Level.Minimum)
                .OrderBy(l => l.WasLow)
                .Select(l => l.Level),
        ];
        List<StockLevel> restocked =
        [
            .. levels.Where(l => l.WasLow && l.Level.Total >= l.Level.Minimum).Select(l => l.Level),
        ];

        var place = $"{structureLabel}, {stockpileName}";
        if (levels.Any(l => !l.WasLow && l.Level.Total < l.Level.Minimum))
            return new LevelChange(
                LowType,
                Lines($"{place}: below the minimum", Text(low), maxLines, maxLength),
                low,
                []
            );
        if (restocked.Count > 0)
            return new LevelChange(
                RestockedType,
                Lines($"{place}: restocked", Text([.. restocked, .. low]), maxLines, maxLength),
                low,
                restocked
            );
        return null;
    }

    /// <summary>The total of all entries of the target, in the categories of its form.</summary>
    private static int Total(IReadOnlyDictionary<EntryKey, int> entries, TargetEntry target) =>
        entries
            .Where(e =>
                e.Key.Crated == target.Crated
                && string.Equals(
                    e.Key.CodeName,
                    target.CodeName,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .Sum(e => e.Value);

    private static List<string> Text(IEnumerable<StockLevel> levels) =>
        [.. levels.Select(l => $"{l.Name} ({EventText.Total(l.Total, l.Minimum)})")];
}
