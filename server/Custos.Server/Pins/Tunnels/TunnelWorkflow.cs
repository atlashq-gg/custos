using System.Globalization;
using System.Text.Json.Nodes;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Pins.Stockpiles;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Pins.Tunnels;

/// <summary>The raw settings of a maintenance tunnel.</summary>
/// <param name="FilterMask"><c>DetailValue</c>: a set bit is a category that is on. Bits 9 to 15
/// are always set, so a new tunnel with all categories on has <c>-1</c>.</param>
/// <param name="Range"><c>AltDetailValue</c>: the range in centimetres, 0 to 10000, with no steps
/// of whole metres.</param>
/// <param name="Supplies">The Maintenance Supplies in the public stockpile.</param>
internal sealed record TunnelContent(short FilterMask, short Range, int Supplies);

/// <summary>The section <c>tunnel</c> in <c>find_structures</c>.</summary>
internal sealed record TunnelSection(
    string? Version,
    decimal RangeM,
    IReadOnlyList<string> FiltersOn,
    IReadOnlyList<string> FiltersOff,
    int? Supplies
);

internal sealed record TunnelConfigChange(
    Guid StructureId,
    TunnelVersion? Version,
    TunnelContent Before,
    TunnelContent After,
    DateTimeOffset ObservedAt
);

/// <summary>The data of <see cref="TunnelWorkflow.Type"/>.</summary>
internal sealed record TunnelChangedData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    string OriginGuild,
    string StructureId,
    string StructureLabel,
    int War,
    string? Version,
    decimal RangeM,
    decimal PreviousRangeM,
    IReadOnlyList<string> FiltersOn,
    IReadOnlyList<string> FiltersOff,
    DateTimeOffset ObservedAt
) : EventData(Policy, Message);

/// <summary>
/// The settings of a maintenance tunnel: the filter categories in <c>DetailValue</c> and the range
/// in <c>AltDetailValue</c>. It keeps the current settings and one history row for each change,
/// with the version of the tunnel (<see cref="TunnelVersions"/>). When the server has a broker, it
/// publishes <see cref="Type"/> when a filter or the range changes. The first sighting gives no
/// event.
/// </summary>
internal sealed class TunnelWorkflow(
    CustosDbContext db,
    ServerMetrics metrics,
    EventAudience? audience = null,
    EventPublisher? publisher = null
) : PinWorkflow<TunnelContent>
{
    public const string Type = "tunnel.config.changed";

    /// <summary>The code name of the Maintenance Supplies that a tunnel uses.</summary>
    public const string Supplies = "MaintenanceSupplies";

    private readonly List<TunnelConfigChange> _changes = [];
    private Dictionary<Guid, Tunnel> _current = [];
    private int _war;

    public override string Name => "tunnel";

    public override PinSection Section { get; } =
        new(
            "filters_on gives the categories of structures that the tunnel maintains. supplies is "
                + "the Maintenance Supplies (msupps) in the tunnel.",
            "maintenance tunnels"
        );

    public override IReadOnlySet<string> CodeNames => TunnelVersions.CodeNames;

    public override IReadOnlyList<Type> HistoryEntities => [typeof(TunnelChange)];

    /// <summary>Both values are <c>Int16Property</c> in the file. A pin without
    /// <c>DetailValue</c> gives nothing.</summary>
    public override TunnelContent? Read(PinnedItem item) =>
        item.Details.ContainsKey("DetailValue")
            ? new TunnelContent(
                (short)PinJson.Value<int>(item.Details, "DetailValue"),
                (short)PinJson.Value<int>(item.Details, "AltDetailValue"),
                item.Details[StockpileWorkflow.StockpileInfo] is JsonObject info
                    ? StockpileReader
                        .Entries(info)
                        .Where(e => e.Category == "item" && e.CodeName == Supplies)
                        .Sum(e => e.Quantity)
                    : 0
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
            .Tunnels.Where(t =>
                t.GuildId == upload.GuildId
                && t.WarId == upload.WarId
                && structureIds.Contains(t.StructureId)
            )
            .ToDictionaryAsync(t => t.StructureId, cancellationToken);
    }

    public override async Task ObserveAsync(
        PinContext context,
        TunnelContent content,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var version = TunnelVersions.Select(item.CodeName, _war);
        if (version is null)
            metrics.UnknownVersion(Name);
        var hash = Observations.Hash(
            $"{version?.Id}\n{content.FilterMask}\n{content.Range}\n{content.Supplies}"
        );
        var current = _current.GetValueOrDefault(structureId);

        switch (Observations.Compare(current?.LastSeenAt, current?.ContentHash, seenAt, hash))
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                current!.LastSeenAt = seenAt;
                await db
                    .TunnelChanges.Where(c =>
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
            db.Tunnels.Add(
                new Tunnel
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Version = version?.Id,
                    FilterMask = content.FilterMask,
                    Range = content.Range,
                    Supplies = content.Supplies,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                }
            );
        }
        else
        {
            // Only the settings of the same version compare. The first sighting gives no event.
            var before = new TunnelContent(
                current.FilterMask,
                current.Range,
                current.Supplies ?? 0
            );
            if (
                current.Version == version?.Id
                && (FiltersChanged(version, before, content) || before.Range != content.Range)
            )
                _changes.Add(new TunnelConfigChange(structureId, version, before, content, seenAt));
            current.Version = version?.Id;
            current.FilterMask = content.FilterMask;
            current.Range = content.Range;
            current.Supplies = content.Supplies;
            current.ObservedAt = current.LastSeenAt = seenAt;
            current.ContentHash = hash;
        }

        db.TunnelChanges.Add(
            new TunnelChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                Version = version?.Id,
                FilterMask = content.FilterMask,
                Range = content.Range,
                Supplies = content.Supplies,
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
            .Tunnels.AsNoTracking()
            .Where(t =>
                t.WarId == warId && guilds.Contains(t.GuildId) && ids.Contains(t.StructureId)
            )
            .ToListAsync(cancellationToken);

        return rows.Where(t => keys.Contains((t.GuildId, t.StructureId)))
            .ToDictionary(
                t => t.StructureId,
                object (t) =>
                {
                    var (on, off) = Filters(TunnelVersions.Find(t.Version), t.FilterMask);
                    return new TunnelSection(t.Version, Metres(t.Range), on, off, t.Supplies);
                }
            );
    }

    /// <summary>A change of the padding bits is not a change of a filter.</summary>
    private static bool FiltersChanged(
        TunnelVersion? version,
        TunnelContent before,
        TunnelContent after
    ) => ((before.FilterMask ^ after.FilterMask) & (version?.Bits ?? 0xFFFF)) != 0;

    /// <summary>The filters in the version of the row. Without a version, the names are not
    /// known.</summary>
    private static (IReadOnlyList<string> On, IReadOnlyList<string> Off) Filters(
        TunnelVersion? version,
        short mask
    ) => version?.Filters(mask) ?? ([], []);

    private static decimal Metres(short range) => range / 100m;

    private static string Text(decimal metres) =>
        metres.ToString("0.##", CultureInfo.InvariantCulture) + "m";

    private void Publish(Upload upload, Audience found, EventReader reader, TunnelConfigChange c)
    {
        var label = found.Label(reader, c.StructureId);
        List<string> parts = [];
        if (FiltersChanged(c.Version, c.Before, c.After))
            parts.Add("configuration changed");
        if (c.Before.Range != c.After.Range)
            parts.Add(
                $"range adjusted from {Text(Metres(c.Before.Range))} to "
                    + Text(Metres(c.After.Range))
            );
        var (on, off) = Filters(c.Version, c.After.FilterMask);
        publisher!.Publish(
            Type,
            upload.ReceivedAt,
            new TunnelChangedData(
                reader.Policy,
                new EventMessage(
                    $"{label}: {string.Join("; ", parts)}",
                    $"tunnel:{c.StructureId}",
                    EventMessage.AlertKind
                ),
                reader.Id,
                found.OriginId,
                c.StructureId.ToString(),
                label,
                found.War,
                c.Version?.Id,
                Metres(c.After.Range),
                Metres(c.Before.Range),
                on,
                off,
                c.ObservedAt
            )
        );
    }
}
