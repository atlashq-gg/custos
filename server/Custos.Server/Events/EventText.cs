using System.Globalization;
using Custos.Server.Catalog;

namespace Custos.Server.Events;

/// <summary>The parts that the texts of the stockpile events share.</summary>
internal static class EventText
{
    /// <summary>The limit of the text of a stream message (spec/05-stream.md).</summary>
    public const int SpecMaxLength = 500;

    /// <summary>The head line, then at most <paramref name="maxLines"/> lines and a line
    /// <c>+N more</c> for the others. When the text is longer than <paramref name="maxLength"/>,
    /// it has fewer lines, for example with a long label.</summary>
    public static string Lines(
        string head,
        IReadOnlyList<string> lines,
        int maxLines,
        int maxLength
    )
    {
        for (var shown = Math.Min(lines.Count, maxLines); ; shown--)
        {
            List<string> text = [head, .. lines.Take(shown)];
            if (shown < lines.Count)
                text.Add($"+{Number(lines.Count - shown)} more");
            var joined = string.Join('\n', text);
            if (joined.Length <= maxLength || shown == 0)
                return Cut(joined, maxLength);
        }
    }

    /// <summary>The total of an entry: <c>30</c>, with a minimum <c>50/40</c>, and below the
    /// minimum <c>30/40, low!</c>.</summary>
    public static string Total(int total, int? minimum) =>
        minimum is { } value
            ? $"{Number(total)}/{Number(value)}{(total < value ? ", low!" : "")}"
            : Number(total);

    /// <summary>The name of an entry for a person, with <c>crates</c> for a crated entry.</summary>
    public static string ItemName(string codeName, bool crated, GameCatalog catalog)
    {
        var name = catalog.DisplayName(codeName);
        return crated ? $"{name} crates" : name;
    }

    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Cut(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
