using System.Globalization;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Custos.Server.Events;

/// <summary>A stockpile that an upload changed. A new stockpile has no
/// <paramref name="Before"/>.</summary>
internal sealed record StockpileDiff(
    Guid StockpileId,
    Guid StructureId,
    string? Name,
    IReadOnlyDictionary<EntryKey, int>? Before,
    IReadOnlyDictionary<EntryKey, int> After,
    DateTimeOffset ObservedAt
);

/// <summary>The data of an event of the type <c>stockpile.changed</c>.</summary>
internal sealed record StockpileChangedData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StockpileId,
    string StockpileName,
    string StructureId,
    string StructureLabel,
    int War,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// Makes the events of the stockpile changes of an upload, after its commit, for each guild of the
/// <see cref="Audience"/>. The text holds the labels that the guild sees.
/// </summary>
internal sealed class StockpileEvents(
    EventAudience audience,
    GameCatalog catalog,
    EventPublisher publisher,
    IOptions<CustosOptions> options
)
{
    public const string Type = "stockpile.changed";

    public Task PublishAsync(
        Upload upload,
        IReadOnlyList<StockpileDiff> diffs,
        CancellationToken cancellationToken
    ) =>
        audience.PublishAsync(
            upload,
            diffs.Select(d => d.StructureId),
            found =>
            {
                foreach (var reader in found.Readers)
                foreach (var diff in diffs)
                    Publish(upload, found, reader, diff);
            },
            cancellationToken
        );

    private void Publish(Upload upload, Audience found, EventReader reader, StockpileDiff diff)
    {
        var label = found.Label(reader, diff.StructureId);
        var name = diff.Name ?? "Public";
        var text = ChangeText.Make(
            label,
            name,
            diff.Before,
            diff.After,
            catalog,
            options.Value.ChangeTextMaxChanges,
            options.Value.ChangeTextMaxLength
        );
        if (text is null)
            return;

        publisher.Publish(
            Type,
            upload.ReceivedAt,
            new StockpileChangedData(
                reader.Policy,
                new EventMessage(text, $"stockpile:{diff.StockpileId}"),
                reader.Id,
                found.OriginId,
                diff.StockpileId.ToString(),
                name,
                diff.StructureId.ToString(),
                label,
                found.War,
                diff.ObservedAt
            )
        );
    }
}
