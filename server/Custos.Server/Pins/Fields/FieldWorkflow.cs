using System.Text.Json.Nodes;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Pins.Stockpiles;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Fields;

/// <summary>The values of a resource field.</summary>
/// <param name="Nodes"><c>DetailValue</c>: the resource nodes that remain. 0 is a depleted
/// field.</param>
/// <param name="Stored">The total in the harvesters at the field: the items of the public
/// stockpile.</param>
internal sealed record FieldContent(short Nodes, int Stored);

/// <summary>The section <c>field</c> in <c>find_structures</c>: only for a depleted field
/// (<see cref="Field.DepletedAt"/>).</summary>
internal sealed record FieldSection(DateTimeOffset DepletedAt);

/// <summary>A change of a field that gives an event. <see cref="Before"/> and <see
/// cref="PreviousSeenAt"/> are <c>null</c> for the first sighting of a full field.</summary>
internal sealed record FieldEvent(
    string Type,
    Guid StructureId,
    FieldContent? Before,
    FieldContent After,
    DateTimeOffset? PreviousSeenAt,
    DateTimeOffset ObservedAt
);

/// <summary>The data of <see cref="FieldWorkflow.SpawnedType"/>, <see
/// cref="FieldWorkflow.DepletedType"/>, and <see cref="FieldWorkflow.FullType"/>. The change
/// happened between <c>PreviousSeenAt</c>, the last sighting before it, and
/// <c>ObservedAt</c>.</summary>
internal sealed record FieldChangedData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StructureId,
    string StructureLabel,
    int War,
    int Nodes,
    int? PreviousNodes,
    int Stored,
    int? PreviousStored,
    DateTimeOffset? PreviousSeenAt,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// The resource fields (issue #216): the resource nodes that remain in <c>DetailValue</c>, and the
/// total in the harvesters at the field, from the public stockpile. It keeps the current state and
/// one history row for each change. The pin changes only when a player views the field, so the
/// history gives each spawn as a window between two sightings. When the server has a broker, it
/// publishes <see cref="SpawnedType"/> when the nodes go up, <see cref="DepletedType"/> when they
/// reach 0, and <see cref="FullType"/> in each upload with full harvesters. The first sighting
/// gives no spawn or depletion event.
/// </summary>
internal sealed class FieldWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<FieldContent>
{
    public const string SpawnedType = "field.spawned";
    public const string DepletedType = "field.depleted";
    public const string FullType = "field.full";
    public const string OilField = "OilField";

    /// <summary>The total at which the harvesters of a field count as full. They hold at most 150
    /// Oil at an oil field and 7500 at another field (the Maintainer, issue #216). A harvester
    /// finishes an order only when its output fits, so a manual input of less than one order stops
    /// it below the capacity. The threshold allows this three times: 15 below the capacity of an
    /// oil field, and 150 below the capacity of another field (issue #260).</summary>
    public static int FullAt(string codeName) => codeName == OilField ? 150 - 15 : 7500 - 150;

    /// <summary>The widest spawn window that gives a respawn interval (issue #298). A field that
    /// nobody views for a long time would spoil the percentiles.</summary>
    internal static readonly TimeSpan RespawnWindow = TimeSpan.FromHours(1);

    /// <summary>The estimated respawn interval of a depleted field that spawned at the sighting
    /// <paramref name="seenAt"/>: the middle of the spawn window (from the last sighting at 0
    /// nodes) minus the depletion. <c>null</c> without a depletion or for a window wider than
    /// <see cref="RespawnWindow"/>.</summary>
    internal static TimeSpan? RespawnInterval(Field current, DateTimeOffset seenAt) =>
        current.DepletedAt is { } depletedAt && seenAt - current.LastSeenAt <= RespawnWindow
            ? current.LastSeenAt + (seenAt - current.LastSeenAt) / 2 - depletedAt
            : null;

    private readonly List<FieldEvent> _changes = [];
    private Dictionary<Guid, Field> _current = [];

    public override string Name => "field";

    public override PinSection Section { get; } =
        new(
            "depleted_at is the first sighting at 0 nodes after a sighting with nodes.",
            "resource fields"
        );

    public override IReadOnlySet<string> CodeNames { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "SalvageField",
            "SulfurField",
            "CoalField",
            "ComponentsField",
            OilField,
        };

    public override IReadOnlyList<Type> HistoryEntities => [typeof(FieldChange)];

    /// <summary><c>DetailValue</c> is an <c>Int16Property</c> in the file. A pin without it gives
    /// nothing.</summary>
    public override FieldContent? Read(PinnedItem item) =>
        item.Details.ContainsKey("DetailValue")
            ? new FieldContent(
                (short)PinJson.Value<int>(item.Details, "DetailValue"),
                item.Details[StockpileWorkflow.StockpileInfo] is JsonObject info
                    ? StockpileReader
                        .Entries(info)
                        .Where(e => e.Category == "item")
                        .Sum(e => e.Quantity)
                    : 0
            )
            : null;

    public override async Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    ) =>
        _current = await db
            .Fields.Where(f =>
                f.GuildId == upload.GuildId
                && f.WarId == upload.WarId
                && structureIds.Contains(f.StructureId)
            )
            .ToDictionaryAsync(f => f.StructureId, cancellationToken);

    public override async Task ObserveAsync(
        PinContext context,
        FieldContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var hash = Observations.Hash($"{content.Nodes}\n{content.Stored}");
        var current = _current.GetValueOrDefault(structureId);

        var observation = Observations.Compare(
            current?.LastSeenAt,
            current?.ContentHash,
            seenAt,
            hash
        );

        // Full harvesters stop, so each upload that is not stale gives an event, also the first
        // sighting and an unchanged state.
        if (observation != Observation.Stale && content.Stored >= FullAt(item.CodeName))
            _changes.Add(
                new FieldEvent(
                    FullType,
                    structureId,
                    current is null ? null : new FieldContent(current.Nodes, current.Stored),
                    content,
                    current?.LastSeenAt,
                    seenAt
                )
            );

        switch (observation)
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                current!.LastSeenAt = seenAt;
                await db
                    .FieldChanges.Where(c =>
                        c.GuildId == upload.GuildId
                        && c.WarId == upload.WarId
                        && c.StructureId == structureId
                        && c.ObservedAt == current.ObservedAt
                    )
                    .ExecuteUpdateAsync(
                        c => c.SetProperty(x => x.LastSeenAt, seenAt),
                        cancellationToken
                    );
                return;
        }

        if (current is null)
        {
            db.Fields.Add(
                new Field
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Nodes = content.Nodes,
                    Stored = content.Stored,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            // The first sighting gives no event and no depletion. A field refills only after it
            // is depleted, so each rise of the nodes is a spawn. An oil field has no nodes.
            var type =
                content.Nodes > current.Nodes ? SpawnedType
                : content.Nodes == 0 && current.Nodes > 0 && item.CodeName != OilField
                    ? DepletedType
                : null;
            if (type == DepletedType)
                current.DepletedAt = seenAt;
            else if (type == SpawnedType)
            {
                if (RespawnInterval(current, seenAt) is { } interval)
                    metrics.FieldRespawn(upload.GuildId, item.CodeName, interval);
                current.DepletedAt = null;
            }
            if (type is not null)
                _changes.Add(
                    new FieldEvent(
                        type,
                        structureId,
                        new FieldContent(current.Nodes, current.Stored),
                        content,
                        current.LastSeenAt,
                        seenAt
                    )
                );
            current.Nodes = content.Nodes;
            current.Stored = content.Stored;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.FieldChanges.Add(
            new FieldChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Nodes = content.Nodes,
                Stored = content.Stored,
            }
        );
    }

    public override Task PublishAsync(Upload upload, CancellationToken cancellationToken) =>
        audience is null || publisher is null || _changes.Count == 0
            ? Task.CompletedTask
            : audience.PublishAsync(
                upload,
                _changes.Select(c => c.StructureId),
                found =>
                {
                    foreach (var reader in found.Readers)
                    foreach (var change in _changes)
                        Publish(upload, found, reader, change);
                    return Task.CompletedTask;
                },
                cancellationToken
            );

    public override async Task<IReadOnlyDictionary<Guid, object>> SectionsAsync(
        Guid warId,
        IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
        CancellationToken cancellationToken
    )
    {
        var guilds = structures.Select(s => s.GuildId).Distinct().ToList();
        var ids = structures.Select(s => s.StructureId).ToList();
        var keys = structures.ToHashSet();
        var rows = await db
            .Fields.AsNoTracking()
            .Where(f =>
                f.WarId == warId
                && f.DepletedAt != null
                && guilds.Contains(f.GuildId)
                && ids.Contains(f.StructureId)
            )
            .ToListAsync(cancellationToken);

        return rows.Where(f => keys.Contains((f.GuildId, f.StructureId)))
            .ToDictionary(f => f.StructureId, object (f) => new FieldSection(f.DepletedAt!.Value));
    }

    private void Publish(Upload upload, Audience found, EventReader reader, FieldEvent e)
    {
        var label = found.Label(reader, e.StructureId);
        var reference = $"field:{e.StructureId}";
        var message = e.Type switch
        {
            SpawnedType => new EventMessage(
                $"{label}: field spawned ({e.After.Nodes} nodes)",
                reference,
                EventMessage.AlertKind
            ),
            FullType => new EventMessage(
                $"{label}: storage full ({e.After.Stored})",
                reference,
                EventMessage.AlertKind
            ),
            _ => new EventMessage($"{label}: field depleted", reference),
        };
        publisher!.Publish(
            e.Type,
            upload.ReceivedAt,
            new FieldChangedData(
                reader.Policy,
                message,
                reader.Id,
                found.OriginId,
                e.StructureId.ToString(),
                label,
                found.War,
                e.After.Nodes,
                e.Before?.Nodes,
                e.After.Stored,
                e.Before?.Stored,
                e.PreviousSeenAt,
                e.ObservedAt
            )
        );
    }
}
