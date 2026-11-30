using System.Globalization;
using System.Text;
using Custos.Server.Catalog;
using Custos.Server.Storage;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Discord;

/// <summary>
/// The lookups and the replies of the target commands. Each reply is ephemeral, and mentions
/// nobody. A list of entries that is too long for a message is in the attached file only.
/// </summary>
public sealed class TargetReplies(
    GuildRecords records,
    WarRegistry wars,
    StockpileTargets targets,
    GameCatalog catalog,
    AttachmentReader reader
)
{
    public const int HistoryLimit = 10;
    public const string NoStockpile =
        "The guild cannot read a stockpile with this name in the " + "current war.";
    public const string NoTemplate = "The guild has no template with this name.";

    /// <summary>The limit of Discord for the content of a message, with space for the
    /// text.</summary>
    private const int MaxContentLength = 1800;

    /// <summary>The stockpile of an autocomplete choice, or of a name that a user typed, in the
    /// current war.</summary>
    public async Task<StockpileName?> StockpileAsync(Interaction interaction, string value)
    {
        if (await wars.CurrentAsync(default) is not { } war)
            return null;
        var names = await records.StockpileNamesAsync(
            interaction.GuildId!.Value,
            war.WarId,
            default
        );
        return Guid.TryParse(value, out var id)
            ? names.FirstOrDefault(n => n.StockpileId == id)
            : names.FirstOrDefault(n =>
                string.Equals(n.Name, value.Trim(), StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>The template of an autocomplete choice, or of a name that a user typed.</summary>
    public async Task<Guid?> TemplateAsync(long guildId, string value)
    {
        var templates = await targets.ListTemplatesAsync(guildId, default);
        return (
            Guid.TryParse(value, out var id)
                ? templates.FirstOrDefault(t => t.TemplateId == id)
                : templates.FirstOrDefault(t =>
                    string.Equals(t.Name, value.Trim(), StringComparison.OrdinalIgnoreCase)
                )
        )?.TemplateId;
    }

    /// <summary>The entries of a file, or the reason why the server cannot read them.</summary>
    public async Task<(IReadOnlyList<TargetEntry>? Entries, string? Refusal)> ReadAsync(
        Attachment file
    )
    {
        var (text, refusal) = await reader.ReadAsync(
            file,
            AttachmentReader.TargetsMaxBytes,
            default
        );
        return text is null ? (null, refusal) : StockpileTargets.Parse(text);
    }

    /// <summary>The entries as lines, and as a file.</summary>
    public InteractionMessageProperties Show(
        string text,
        IReadOnlyList<TargetEntry> entries,
        string fileName
    )
    {
        var lines = entries.Count == 0 ? "No targets." : Lines(null, entries.Select(Line));
        var content =
            text.Length + lines.Length < MaxContentLength
                ? $"{text}\n{lines}"
                : $"{text} The entries are in the file.";
        return Text(content)
            .WithAttachments([
                new AttachmentProperties(
                    fileName,
                    new MemoryStream(Encoding.UTF8.GetBytes(StockpileTargets.ToJson(entries)))
                ),
            ]);
    }

    public InteractionMessageProperties Changed(
        TargetResult<IReadOnlyList<TargetEntry>> result,
        StockpileName stockpile,
        string fileName
    ) =>
        result.Value is { } entries
            ? Show($"The server changed the targets of {stockpile.Name}.", entries, fileName)
            : Text($"The server did not change the targets. {result.Refusal}");

    public InteractionMessageProperties TemplateChanged(
        TargetResult<TemplateRecord> result,
        string verb
    ) =>
        result.Value is { } template
            ? Show(
                $"The server {verb} the template {template.Name}.",
                template.Entries,
                $"custos-template-{template.TemplateId}.json"
            )
            : Text($"The server did not change the template. {result.Refusal}");

    /// <summary>One entry, for example <c>- Rifle crates: minimum 40, priority 1</c>.</summary>
    internal string Line(TargetEntry entry)
    {
        var name = catalog.DisplayName(entry.CodeName);
        List<string> values = [];
        if (entry.Minimum is { } minimum)
            values.Add($"minimum {Number(minimum)}");
        if (entry.Priority is { } priority)
            values.Add($"priority {Number(priority)}");
        return $"- {name}{(entry.Crated ? " crates" : "")}: {string.Join(", ", values)}";
    }

    /// <summary>One change of the history, with the time and the user as Discord
    /// mentions.</summary>
    public static string Change(
        DateTimeOffset changedAt,
        ulong userId,
        string action,
        string? mode,
        int entries
    ) =>
        $"- <t:{changedAt.ToUnixTimeSeconds()}:f> <@{userId}>: {action}"
        + (mode is null ? "" : $" ({mode})")
        + $", {Number(entries)} {(entries == 1 ? "entry" : "entries")}";

    public static string History(string title, IEnumerable<string> changes)
    {
        var lines = changes.ToList();
        return lines.Count == 0 ? $"{title}\nNo changes." : Lines(title, lines);
    }

    /// <summary>The title, then each line that fits in a message.</summary>
    public static string Lines(string? title, IEnumerable<string> lines)
    {
        var text = new StringBuilder(title);
        foreach (var line in lines)
        {
            if (text.Length + line.Length + 1 > MaxContentLength)
                return text.Append("\n…").ToString();
            if (text.Length > 0)
                text.Append('\n');
            text.Append(line);
        }
        return text.ToString();
    }

    public static InteractionMessageProperties Text(string text) =>
        new InteractionMessageProperties()
            .WithContent(text)
            .WithAllowedMentions(AllowedMentionsProperties.None)
            .WithFlags(MessageFlags.Ephemeral);

    /// <summary>Defers the response, because a file can take more than the 3 seconds of a first
    /// response, and sends the reply as a follow-up.</summary>
    public static async Task DeferAsync(
        Interaction interaction,
        Func<Task<InteractionMessageProperties>> reply
    )
    {
        await interaction.SendResponseAsync(
            InteractionCallback.DeferredMessage(MessageFlags.Ephemeral)
        );
        await interaction.SendFollowupMessageAsync(await reply());
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Completes the option <c>stockpile</c> with the stockpiles of the current war that the guild
/// can read. A member without the access <c>read</c> or <c>targets</c> gets no choices.
/// </summary>
public sealed class StockpileAutocomplete(
    GuildRecords records,
    WarRegistry wars,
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
            || (
                await InteractionAccess.GrantedAsync(context.Interaction, settings)
                & (GuildAccess.Read | GuildAccess.Targets)
            ) == GuildAccess.None
            || await wars.CurrentAsync(default) is not { } war
        )
        {
            return [];
        }

        var names = await records.StockpileNamesAsync(guildId, war.WarId, default);
        return Choices.Of(names.Select(n => (n.Name, n.StockpileId.ToString())), option.Value);
    }
}

/// <summary>
/// Completes the options <c>template</c> and <c>from</c> with the templates of the guild. A member
/// without the access <c>read</c> or <c>targets</c> gets no choices.
/// </summary>
public sealed class TemplateAutocomplete(StockpileTargets targets, GuildSettingsStore settings)
    : IAutocompleteProvider<AutocompleteInteractionContext>
{
    public async ValueTask<IEnumerable<ApplicationCommandOptionChoiceProperties>?> GetChoicesAsync(
        ApplicationCommandInteractionDataOption option,
        AutocompleteInteractionContext context
    )
    {
        if (
            context.Interaction.GuildId is not { } guildId
            || (
                await InteractionAccess.GrantedAsync(context.Interaction, settings)
                & (GuildAccess.Read | GuildAccess.Targets)
            ) == GuildAccess.None
        )
        {
            return [];
        }

        var templates = await targets.ListTemplatesAsync((long)guildId, default);
        return Choices.Of(templates.Select(t => (t.Name, t.TemplateId.ToString())), option.Value);
    }
}

/// <summary>The choices of an autocomplete option.</summary>
internal static class Choices
{
    /// <summary>The limits of Discord for a list of choices and for the name of a
    /// choice.</summary>
    public const int Max = 25;
    public const int MaxNameLength = 100;

    /// <summary>The choices whose name holds <paramref name="text"/>, without regard to
    /// case.</summary>
    public static IEnumerable<ApplicationCommandOptionChoiceProperties> Of(
        IEnumerable<(string Name, string Value)> items,
        string? text
    ) =>
        items
            .Where(i => i.Name.Contains(text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase))
            .Take(Max)
            .Select(i => new ApplicationCommandOptionChoiceProperties(
                i.Name.Length > MaxNameLength ? i.Name[..MaxNameLength] : i.Name,
                i.Value
            ));
}
