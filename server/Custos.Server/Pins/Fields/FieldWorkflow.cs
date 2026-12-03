using System.Text.Json.Nodes;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Pins.Stockpiles;
using Custos.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Fields;

/// <summary>The values of a resource field.</summary>
/// <param name="Nodes"><c>DetailValue</c>: the resource nodes that remain. 0 is a depleted
/// field.</param>
/// <param name="Stored">The total in the harvesters at the field: the items of the public
/// stockpile.</param>
internal sealed record FieldContent(short Nodes, int Stored);

/// <summary>The section <c>field</c> in <c>find_structures</c>.</summary>
internal sealed record FieldSection(
    int? Nodes,
    int Stored,
    int Capacity,
    DateTimeOffset? DepletedSince,
    DateTimeOffset ObservedAt,
    IReadOnlyList<FieldSpawn> Spawns
);

/// <summary>A spawn of a field between two sightings: the last sighting before the nodes went up,
/// and the first sighting after.</summary>
internal sealed record FieldSpawn(DateTimeOffset After, DateTimeOffset Before, int Nodes);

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
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<FieldContent>
{
    public const string SpawnedType = "field.spawned";
    public const string DepletedType = "field.depleted";
    public const string FullType = "field.full";
    public const string OilField = "OilField";

    /// <summary>The most that the harvesters of a field hold: 150 Oil for an oil field, and 7500
    /// for another field (the Maintainer, issue #216). Full harvesters stop.</summary>
    public static int Capacity(string codeName) => codeName == OilField ? 150 : 7500;

    /// <summary>The count of spawns in a section, the newest first.</summary>
    public const int SectionSpawns = 5;

    private readonly List<FieldEvent> _changes = [];
    private Dictionary<Guid, Field> _current = [];

    public override string Name => "field";

    public override PinSection Section { get; } =
        new(
            "nodes gives the resource nodes that remain in the field, and 0 is a depleted field. "
                + "An oil field has no nodes. stored is the total in the harvesters at the field. "
                + "depleted_since is the first sighting at 0 nodes. The data changes only when a "
                + "player views the field: each spawn in spawns happened between after and "
                + "before, and nodes is the count after the spawn. spawns gives the last "
                + $"{SectionSpawns} spawns, the newest first. capacity is the most that the "
                + "harvesters hold, and they stop when stored reaches it.",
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
        if (observation != Observation.Stale && content.Stored >= Capacity(item.CodeName))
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

        var depleted = content.Nodes == 0 && item.CodeName != OilField;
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
                    DepletedSince = depleted ? seenAt : null,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            // The first sighting gives no event. A field refills only after it is depleted, so
            // each rise of the nodes is a spawn.
            var type =
                content.Nodes > current.Nodes ? SpawnedType
                : depleted && current.Nodes > 0 ? DepletedType
                : null;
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
            current.DepletedSince = depleted ? current.DepletedSince ?? seenAt : null;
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
                f.WarId == warId && guilds.Contains(f.GuildId) && ids.Contains(f.StructureId)
            )
            .Join(
                db.Structures,
                f => new
                {
                    f.GuildId,
                    f.WarId,
                    f.StructureId,
                },
                s => new
                {
                    s.GuildId,
                    s.WarId,
                    s.StructureId,
                },
                (f, s) => new { Field = f, s.CodeName }
            )
            .ToListAsync(cancellationToken);
        var history = (
            await db
                .FieldChanges.AsNoTracking()
                .Where(c =>
                    c.WarId == warId && guilds.Contains(c.GuildId) && ids.Contains(c.StructureId)
                )
                .OrderBy(c => c.ObservedAt)
                .ToListAsync(cancellationToken)
        ).ToLookup(c => (c.GuildId, c.StructureId));

        return rows.Where(r => keys.Contains((r.Field.GuildId, r.Field.StructureId)))
            .ToDictionary(
                r => r.Field.StructureId,
                object (r) =>
                    new FieldSection(
                        r.CodeName == OilField ? null : r.Field.Nodes,
                        r.Field.Stored,
                        Capacity(r.CodeName),
                        r.Field.DepletedSince,
                        r.Field.ObservedAt,
                        Spawns(history[(r.Field.GuildId, r.Field.StructureId)])
                    )
            );
    }

    /// <summary>The last spawns in the history of a field, the newest first. A spawn is a row with
    /// more nodes than the row before it.</summary>
    internal static IReadOnlyList<FieldSpawn> Spawns(IEnumerable<FieldChange> history) =>
        [
            .. history
                .Zip(history.Skip(1))
                .Where(p => p.Second.Nodes > p.First.Nodes)
                .Select(p => new FieldSpawn(
                    p.First.LastSeenAt,
                    p.Second.ObservedAt,
                    p.Second.Nodes
                ))
                .Reverse()
                .Take(SectionSpawns),
        ];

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
