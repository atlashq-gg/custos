using Custos.Server.Catalog;
using Custos.Server.MapData;
using Custos.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Facilities;

/// <summary>The raw production values of a facility.</summary>
/// <param name="Production"><c>AltDetailValue</c>: the item ID in the high byte, and the progress
/// in percent in the low byte. 0 is an idle facility.</param>
/// <param name="Modification"><c>DetailValue</c>: the installed modification, or 0.</param>
internal sealed record FacilityContent(short Production, short Modification)
{
    /// <summary>The file has an <c>Int16Property</c>, so an item ID of 128 or more is negative as
    /// a <c>short</c>. The ID is read without the sign.</summary>
    public int ItemId => (ushort)Production >> 8;

    public int Progress => Production & 0xFF;

    public bool Idle => Production == 0;
}

/// <summary>The section <c>production</c> in <c>find_structures</c>.</summary>
internal sealed record FacilitySection(
    string? Version,
    string? Modification,
    bool Idle,
    int? ItemId,
    string? CodeName,
    string? Name,
    int Progress,
    DateTimeOffset ObservedAt,
    DateTimeOffset? EstimatedFinishAt
);

/// <summary>
/// The production of an assembly station or a dry dock (issue #199): the item that it builds and
/// its progress, from <c>AltDetailValue</c>, and the installed modification, from
/// <c>DetailValue</c>. It keeps the current production and one history row for each change, with
/// the version of the facility (<see cref="FacilityVersions"/>). Thus the history gives the start
/// and the rate of each build. It publishes no event.
/// </summary>
internal sealed class FacilityWorkflow(CustosDbContext db, GameCatalog catalog)
    : PinWorkflow<FacilityContent>
{
    private Dictionary<Guid, Facility> _current = [];
    private int _war;

    public override string Name => "production";

    public override PinSection Section { get; } =
        new(
            "code_name and name give the item that the facility builds, and progress its progress "
                + "in percent. idle is true when the facility builds nothing. item_id is the ID of "
                + "the item in the game; without code_name, the item is not known. "
                + "estimated_finish_at is observed_at plus the rest of the build time: a build "
                + "stops without materials or power, so it can finish later. modification is the "
                + "modification that adds items to the facility. version is the facility version.",
            "assembly stations and dry docks"
        );

    public override IReadOnlySet<string> CodeNames => FacilityVersions.CodeNames;

    public override IReadOnlyList<Type> HistoryEntities => [typeof(FacilityChange)];

    /// <summary>Both values are <c>Int16Property</c> in the file. A pin without
    /// <c>AltDetailValue</c> gives nothing.</summary>
    public override FacilityContent? Read(PinnedItem item) =>
        item.Details.ContainsKey("AltDetailValue")
            ? new FacilityContent(
                (short)PinJson.Value<int>(item.Details, "AltDetailValue"),
                item.Details.ContainsKey("DetailValue")
                    ? (short)PinJson.Value<int>(item.Details, "DetailValue")
                    : (short)0
            )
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
            .Facilities.Where(f =>
                f.GuildId == upload.GuildId
                && f.WarId == upload.WarId
                && structureIds.Contains(f.StructureId)
            )
            .ToDictionaryAsync(f => f.StructureId, cancellationToken);
    }

    public override async Task ObserveAsync(
        PinContext context,
        FacilityContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var version = FacilityVersions.Select(item.CodeName, _war);
        var hash = Observations.Hash(
            $"{version?.Id}\n{content.Production}\n{content.Modification}"
        );
        var current = _current.GetValueOrDefault(structureId);

        switch (Observations.Compare(current?.LastSeenAt, current?.ContentHash, seenAt, hash))
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                current!.LastSeenAt = seenAt;
                await db
                    .FacilityChanges.Where(c =>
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
            db.Facilities.Add(
                new Facility
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Version = version?.Id,
                    Production = content.Production,
                    Modification = content.Modification,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            current.Version = version?.Id;
            current.Production = content.Production;
            current.Modification = content.Modification;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.FacilityChanges.Add(
            new FacilityChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Version = version?.Id,
                Production = content.Production,
                Modification = content.Modification,
            }
        );
    }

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
            .Facilities.AsNoTracking()
            .Where(f =>
                f.WarId == warId && guilds.Contains(f.GuildId) && ids.Contains(f.StructureId)
            )
            .ToListAsync(cancellationToken);

        return rows.Where(f => keys.Contains((f.GuildId, f.StructureId)))
            .ToDictionary(f => f.StructureId, object (f) => ToSection(f));
    }

    /// <summary>The item in the version of the row, never in the newest version.</summary>
    private FacilitySection ToSection(Facility row)
    {
        var content = new FacilityContent(row.Production, row.Modification);
        var version = FacilityVersions.Find(row.Version);
        var modification =
            row.Modification == 0
                ? null
                : version?.Modifications.GetValueOrDefault(row.Modification)?.Name
                    ?? $"modification {row.Modification}";
        if (content.Idle)
            return new(row.Version, modification, true, null, null, null, 0, row.ObservedAt, null);

        var item = version?.Item(row.Modification, content.ItemId);
        return new(
            row.Version,
            modification,
            false,
            content.ItemId,
            item?.CodeName,
            item is null ? null : catalog.DisplayName(item.CodeName),
            content.Progress,
            row.ObservedAt,
            item is null
                ? null
                : row.ObservedAt.AddSeconds(item.Seconds * (100 - content.Progress) / 100.0)
        );
    }
}
