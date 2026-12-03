using System.Text.Json.Nodes;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Tech;

/// <summary>The progress of each tech item in percent, in the order of <c>Values</c>.</summary>
internal sealed record TechContent(IReadOnlyList<short> Progress);

/// <summary>The section of a structure in <c>find_structures</c>.</summary>
internal sealed record TechSection(string? Version, IReadOnlyList<TechItem> Items);

internal sealed record TechItem(string Name, int Progress);

/// <summary>The tech items of a structure that an upload unlocked.</summary>
internal sealed record TechUnlock(
    Guid StructureId,
    string? Version,
    IReadOnlyList<string> Items,
    DateTimeOffset ObservedAt
);

/// <summary>The data of an event of the type <c>tech.changed</c>.</summary>
internal sealed record TechChangedData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StructureId,
    string StructureLabel,
    int War,
    string? Version,
    IReadOnlyList<string> Unlocked,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// The tech of a structure, for example of a bunker base, an encampment, a relic base, a town
/// base (issue #191), or a Safe House (issue #225): the progress of each tech item in
/// <c>Values</c>. It keeps the current progress and one history row for each change, with the
/// version of the tech (<see cref="TechVersions"/>). When the server has a broker, it publishes
/// <see cref="Type"/> when an item reaches 100 %. A drop gives no event.
/// </summary>
internal sealed class TechWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<TechContent>
{
    public const string Type = "tech.changed";
    private const int Unlocked = 100;

    private readonly List<TechUnlock> _unlocks = [];
    private Dictionary<Guid, StructureTech> _current = [];
    private int _war;

    public override string Name => "tech";

    public override PinSection Section { get; } =
        new(
            "items gives the progress of each tech item in percent, and 100 is unlocked. An item "
                + "that is not in items is locked (0 %). version is the tech version of the "
                + "structure."
        );

    public override IReadOnlySet<string> CodeNames => TechVersions.CodeNames;

    public override IReadOnlyList<Type> HistoryEntities => [typeof(StructureTechChange)];

    public override TechContent? Read(PinnedItem item) =>
        item.Details["Values"] is JsonArray { Count: > 0 } values
            ? new TechContent([
                .. values.Select(v =>
                    v is JsonValue value && value.TryGetValue<int>(out var progress)
                        ? (short)progress
                        : throw new GvasFormatException("The file has no valid Values.")
                ),
            ])
            : null;

    public override async Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    )
    {
        _war = await db
            .Wars.Where(w => w.WarId == upload.WarId)
            .Select(w => w.WarNumber)
            .SingleAsync(cancellationToken);
        _current = await db
            .StructureTech.Where(t =>
                t.GuildId == upload.GuildId
                && t.WarId == upload.WarId
                && structureIds.Contains(t.StructureId)
            )
            .ToDictionaryAsync(t => t.StructureId, cancellationToken);
    }

    public override async Task ObserveAsync(
        PinContext context,
        TechContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var progress = content.Progress.ToArray();
        var version = TechVersions.Select(item.CodeName, progress.Length, _war);
        if (version is null)
            metrics.UnknownVersion(Name);
        var hash = Observations.Hash($"{version?.Id}\n{string.Join(',', progress)}");
        var current = _current.GetValueOrDefault(structureId);

        switch (Observations.Compare(current?.LastSeenAt, current?.ContentHash, seenAt, hash))
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                current!.LastSeenAt = seenAt;
                await db
                    .StructureTechChanges.Where(c =>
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
            db.StructureTech.Add(
                new StructureTech
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Version = version?.Id,
                    Progress = progress,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            // Only the progress of the same version compares. The first sighting gives no event.
            if (current.Version == version?.Id)
                AddUnlock(structureId, version, current.Progress, progress, seenAt);
            current.Version = version?.Id;
            current.Progress = progress;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.StructureTechChanges.Add(
            new StructureTechChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Version = version?.Id,
                Progress = progress,
            }
        );
    }

    public override Task PublishAsync(Upload upload, CancellationToken cancellationToken) =>
        audience is null || publisher is null || _unlocks.Count == 0
            ? Task.CompletedTask
            : audience.PublishAsync(
                upload,
                _unlocks.Select(u => u.StructureId),
                found =>
                {
                    foreach (var reader in found.Readers)
                    foreach (var unlock in _unlocks)
                        Publish(upload, found, reader, unlock);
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
            .StructureTech.AsNoTracking()
            .Where(t =>
                t.WarId == warId && guilds.Contains(t.GuildId) && ids.Contains(t.StructureId)
            )
            .ToListAsync(cancellationToken);

        return rows.Where(t => keys.Contains((t.GuildId, t.StructureId)))
            .ToDictionary(t => t.StructureId, object (t) => ToSection(t));
    }

    /// <summary>The items in the version of the row, never in the newest version. A locked item
    /// (0 %) is not in the section (issue #191).</summary>
    private static TechSection ToSection(StructureTech tech)
    {
        var version = TechVersions.Find(tech.Version);
        return new TechSection(
            tech.Version,
            [
                .. tech
                    .Progress.Select((p, i) => new TechItem(TechVersion.ItemName(version, i), p))
                    .Where(item => item.Progress > 0),
            ]
        );
    }

    private void AddUnlock(
        Guid structureId,
        TechVersion? version,
        short[] before,
        short[] after,
        DateTimeOffset seenAt
    )
    {
        List<string> items =
        [
            .. after
                .Select((progress, index) => (progress, index))
                .Where(p =>
                    p.progress >= Unlocked && p.index < before.Length && before[p.index] < Unlocked
                )
                .Select(p => TechVersion.ItemName(version, p.index)),
        ];
        if (items.Count > 0)
            _unlocks.Add(new TechUnlock(structureId, version?.Id, items, seenAt));
    }

    private void Publish(Upload upload, Audience found, EventReader reader, TechUnlock unlock)
    {
        var label = found.Label(reader, unlock.StructureId);
        publisher!.Publish(
            Type,
            upload.ReceivedAt,
            new TechChangedData(
                reader.Policy,
                new EventMessage(
                    $"{label}: tech unlocked: {string.Join(", ", unlock.Items)}",
                    $"tech:{unlock.StructureId}"
                ),
                reader.Id,
                found.OriginId,
                unlock.StructureId.ToString(),
                label,
                found.War,
                unlock.Version,
                unlock.Items,
                unlock.ObservedAt
            )
        );
    }
}
