using System.Globalization;
using Custos.Server.Catalog;
using Custos.Server.Storage;

namespace Custos.Server.Events;

/// <summary>
/// The text of a stockpile change for a person. The first line names the place. Each next line
/// gives one change as a signed difference and the new total, the most important change first. An
/// entry with a minimum also gives the minimum after the total, and <c>low!</c> when the total is
/// below it. The last line gives the number of changes that the text leaves out:
/// <code>
/// Fort Barley Seaport, Main
/// Rifle crates -10 (30/40, low!)
/// Basic Materials -400 (0)
/// +5 more
/// </code>
/// A new stockpile gets one line: <c>Fort Barley Seaport, Main: new, 12 items</c>.
/// </summary>
internal static class ChangeText
{
    /// <summary>The limit of the text of a stream message (spec/05-stream.md).</summary>
    public const int SpecMaxLength = 500;

    /// <summary>The text for the change from <paramref name="before"/> to
    /// <paramref name="after"/>. A new stockpile has no <paramref name="before"/>. Null when no
    /// quantity changed, for example when only an entry with the quantity 0 came or went. The text
    /// has at most <paramref name="maxChanges"/> change lines and <paramref name="maxLength"/>
    /// characters. <paramref name="targets"/> ranks the changes.</summary>
    public static string? Make(
        string structureLabel,
        string stockpileName,
        IReadOnlyDictionary<EntryKey, int>? before,
        IReadOnlyDictionary<EntryKey, int> after,
        IReadOnlyList<TargetEntry> targets,
        GameCatalog catalog,
        int maxChanges,
        int maxLength
    )
    {
        var place = $"{structureLabel}, {stockpileName}";
        if (before is null)
        {
            var count = after.Count(e => e.Value != 0);
            return Cut($"{place}: new, {count} {(count == 1 ? "item" : "items")}", maxLength);
        }

        var changes = Rank(before, after, targets, catalog).Select(Line).ToList();
        if (changes.Count == 0)
            return null;

        // Fewer change lines when the text is too long, for example with a long label.
        for (var shown = Math.Min(changes.Count, maxChanges); ; shown--)
        {
            List<string> lines = [place, .. changes.Take(shown)];
            if (shown < changes.Count)
                lines.Add($"+{Number(changes.Count - shown)} more");
            var text = string.Join('\n', lines);
            if (text.Length <= maxLength || shown == 0)
                return Cut(text, maxLength);
        }
    }

    /// <summary>
    /// The changes, the most important first (issue #63). First a new total below the minimum of
    /// its target, then the priority rank of the target, then ranking option A of issue #51: an
    /// entry that goes to 0, then the largest change in crates, then a decrease before an increase
    /// of the same size. A crated entry counts as crates. A loose entry is divided by its crate
    /// size from the catalog, or counts as is without one.
    /// </summary>
    private static IEnumerable<EntryChange> Rank(
        IReadOnlyDictionary<EntryKey, int> before,
        IReadOnlyDictionary<EntryKey, int> after,
        IReadOnlyList<TargetEntry> targets,
        GameCatalog catalog
    )
    {
        var byKey = targets.ToDictionary(t => (t.CodeName.ToUpperInvariant(), t.Crated));
        return before
            .Keys.Union(after.Keys)
            .Select(k => new EntryChange(
                k,
                before.GetValueOrDefault(k),
                after.GetValueOrDefault(k),
                byKey.GetValueOrDefault((k.CodeName.ToUpperInvariant(), k.Crated)),
                Name(k, catalog)
            ))
            .Where(c => c.Before != c.After)
            .OrderByDescending(c => c.Below)
            .ThenBy(c => c.Target?.Priority ?? int.MaxValue)
            .ThenByDescending(c => c.After == 0)
            .ThenByDescending(c => Math.Abs(c.After - c.Before) / (double)CrateSize(c.Key, catalog))
            .ThenBy(c => c.After > c.Before)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A line of a change: <c>name change (current)</c>. With a minimum, the current
    /// total also gives the minimum, and <c>low!</c> when the total is below it.</summary>
    private static string Line(EntryChange c)
    {
        var total = c.Target?.Minimum is { } minimum
            ? $"{Number(c.After)}/{Number(minimum)}{(c.Below ? ", low!" : "")}"
            : Number(c.After);
        return $"{c.Name} {Signed(c.After - c.Before)} ({total})";
    }

    private static int CrateSize(EntryKey key, GameCatalog catalog) =>
        key.Crated ? 1
        : catalog.Find(key.CodeName)?.CrateSize is > 0 and var size ? size
        : 1;

    private static string Name(EntryKey key, GameCatalog catalog)
    {
        var name = catalog.DisplayName(key.CodeName);
        return key.Crated ? $"{name} crates" : name;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Signed(int value) =>
        value.ToString("+0;-0", CultureInfo.InvariantCulture);

    private static string Cut(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";

    /// <summary>The change of one entry, with the target of the entry.</summary>
    private sealed record EntryChange(
        EntryKey Key,
        int Before,
        int After,
        TargetEntry? Target,
        string Name
    )
    {
        /// <summary>True when the new total is below the minimum of the target.</summary>
        public bool Below => After < Target?.Minimum;
    }
}

/// <summary>The key of a stockpile entry: its category and its code name.</summary>
internal readonly record struct EntryKey(string Category, string CodeName)
{
    /// <summary>True for an entry in crates, for example the category <c>item_crate</c>.</summary>
    public bool Crated => Category.EndsWith("_crate", StringComparison.Ordinal);
}
