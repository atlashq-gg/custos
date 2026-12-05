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
internal record StockpileChangedData(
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

/// <summary>The data of an event of the type <see cref="LevelText.LowType"/> or <see
/// cref="LevelText.RestockedType"/>: the members of <see cref="StockpileChangedData"/> with the
/// message of the levels, the entries below the minimum, and the entries that went back to the
/// minimum.</summary>
internal sealed record StockpileLevelData : StockpileChangedData
{
    public StockpileLevelData(StockpileChangedData changed, LevelChange level)
        : base(changed)
    {
        Low = level.Low;
        Restocked = level.Restocked;
    }

    public IReadOnlyList<StockLevel> Low { get; }
    public IReadOnlyList<StockLevel> Restocked { get; }
}

/// <summary>
/// Makes the events of the stockpile changes of an upload, after its commit, for each guild of the
/// <see cref="Audience"/>. The text holds the labels that the guild sees, and ranks the changes by
/// the targets of the guild, else by the targets of the guild of the upload, as the labels. A
/// change of the levels of the targets also gives an event of <see cref="LevelText"/>.
/// </summary>
internal sealed class StockpileEvents(
    EventAudience audience,
    StockpileTargets targets,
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
            async found =>
            {
                var stored = await targets.ForEventsAsync(
                    upload.WarId,
                    [.. diffs.Select(d => d.StockpileId)],
                    cancellationToken
                );
                foreach (var reader in found.Readers)
                foreach (var diff in diffs)
                {
                    var entries = stored.GetValueOrDefault((reader.GuildId, diff.StockpileId))
                        ?? stored.GetValueOrDefault((found.Origin, diff.StockpileId))
                        ?? [];
                    Publish(upload, found, reader, diff, entries);
                }
            },
            cancellationToken
        );

    private void Publish(
        Upload upload,
        Audience found,
        EventReader reader,
        StockpileDiff diff,
        IReadOnlyList<TargetEntry> entries
    )
    {
        var label = found.Label(reader, diff.StructureId);
        var name = diff.Name ?? "Public";
        var text = ChangeText.Make(
            label,
            name,
            diff.Before,
            diff.After,
            entries,
            catalog,
            options.Value.ChangeTextMaxChanges,
            options.Value.ChangeTextMaxLength
        );
        // Without a change of a quantity, no level changes either.
        if (text is null)
            return;

        var changed = new StockpileChangedData(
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
        );
        publisher.Publish(Type, upload.ReceivedAt, changed);

        var level = LevelText.Make(
            label,
            name,
            diff.Before,
            diff.After,
            entries,
            catalog,
            options.Value.ChangeTextMaxChanges,
            options.Value.ChangeTextMaxLength
        );
        if (level is not null)
            publisher.Publish(
                level.Type,
                upload.ReceivedAt,
                new StockpileLevelData(
                    changed with
                    {
                        Message = new EventMessage(
                            level.Text,
                            $"stockpile.low:{diff.StockpileId}",
                            level.Type == LevelText.LowType
                                ? EventMessage.AlertKind
                                : EventMessage.EventKind
                        ),
                    },
                    level
                )
            );
    }
}
