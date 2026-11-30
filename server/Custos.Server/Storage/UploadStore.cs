using System.Text.Json.Nodes;
using Custos.Server.Pins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Custos.Server.Storage;

/// <summary>
/// Writes an upload, the structures of its pins, and gives each pin to the workflows that read it
/// (<see cref="PinWorkflows"/>). The structure history keeps a change, not a sighting (<see
/// cref="Observations"/>). After the commit, each workflow publishes its events.
/// </summary>
internal sealed partial class UploadStore(
    CustosDbContext db,
    StructureLabels labels,
    PinWorkflows workflows,
    IOptions<CustosOptions> options,
    ILogger<UploadStore> logger
)
{
    /// <summary>
    /// Saves the upload and its observations. A pin from before <paramref name="warStartedAt"/>
    /// belongs to an earlier war, and the store ignores it.
    /// </summary>
    public async Task SaveAsync(
        Upload upload,
        IReadOnlyList<ReadPin> pins,
        DateTimeOffset warStartedAt,
        CancellationToken cancellationToken
    )
    {
        var (guildId, warId) = (upload.GuildId, upload.WarId);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // One upload of a guild at a time, so that two uploads cannot race on the current state.
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({guildId})",
            cancellationToken
        );

        db.Uploads.Add(upload);

        // If two pins have the same key, the latest pin applies.
        var observed = pins.Where(pin => pin.Item.LastUpdated >= warStartedAt)
            .Select(pin =>
                (
                    Id: EntityIds.Structure(
                        options.Value.Shard,
                        warId,
                        pin.Item.Region,
                        pin.Item.X,
                        pin.Item.Y
                    ),
                    Pin: pin
                )
            )
            .GroupBy(o => o.Id)
            .Select(g => g.MaxBy(o => o.Pin.Item.LastUpdated))
            .ToList();

        var structureIds = observed.Select(o => o.Id).ToList();
        var structures = await db
            .Structures.Where(s =>
                s.GuildId == guildId && s.WarId == warId && structureIds.Contains(s.StructureId)
            )
            .ToDictionaryAsync(s => s.StructureId, cancellationToken);
        await workflows.BeginAsync(upload, structureIds, cancellationToken);

        foreach (var (structureId, pin) in observed)
        {
            var context = new PinContext(
                upload,
                structureId,
                pin.Item,
                Observations.Microseconds(pin.Item.LastUpdated)
            );
            await ObserveStructureAsync(
                context,
                structures.GetValueOrDefault(structureId),
                cancellationToken
            );
            foreach (var (workflow, content) in pin.Contents)
                await workflow.ObserveAsync(context, content, cancellationToken);
        }

        // Each new structure gets its generated label under the lock of the guild.
        var created = db
            .ChangeTracker.Entries<Structure>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();
        await labels.GenerateAsync(guildId, warId, created, cancellationToken);
        await AddPointsAsync(upload, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogSaved(logger, upload.UploadId, guildId, pins.Count, observed.Count);

        await workflows.PublishAsync(upload, cancellationToken);
    }

    /// <summary>Adds the points of the upload to the all-time points of the uploader. An upload
    /// without a Discord user ID gives no points. The lock of the guild orders the
    /// changes.</summary>
    private async Task AddPointsAsync(Upload upload, CancellationToken cancellationToken)
    {
        if (upload.DiscordUserId is not { } userId || upload.StockpilesRefreshed == 0)
            return;

        var points = await db.UploaderPoints.FindAsync([upload.GuildId, userId], cancellationToken);
        if (points is null)
        {
            points = new UploaderPoints { GuildId = upload.GuildId, DiscordUserId = userId };
            db.UploaderPoints.Add(points);
        }
        points.Points += upload.StockpilesRefreshed;
        points.LastUploadAt = upload.ReceivedAt;
    }

    private async Task ObserveStructureAsync(
        PinContext context,
        Structure? structure,
        CancellationToken cancellationToken
    )
    {
        var (upload, structureId, item, seenAt) = context;
        var details = Details(item.Details);
        var hash = Observations.Hash($"{item.CodeName}\n{details}");

        switch (Observations.Compare(structure?.LastSeenAt, structure?.ContentHash, seenAt, hash))
        {
            case Observation.Stale:
                return;
            case Observation.Seen:
                structure!.LastSeenAt = seenAt;
                await db
                    .StructureChanges.Where(c =>
                        c.GuildId == upload.GuildId
                        && c.WarId == upload.WarId
                        && c.StructureId == structureId
                        && c.ObservedAt == structure.ObservedAt
                    )
                    .ExecuteUpdateAsync(
                        c => c.SetProperty(x => x.LastSeenAt, seenAt),
                        cancellationToken
                    );
                return;
        }

        if (structure is null)
        {
            db.Structures.Add(
                new Structure
                {
                    GuildId = upload.GuildId,
                    WarId = upload.WarId,
                    StructureId = structureId,
                    Region = item.Region,
                    X = item.X,
                    Y = item.Y,
                    CodeName = item.CodeName,
                    ObservedAt = seenAt,
                    LastSeenAt = seenAt,
                    ContentHash = hash,
                    Details = details,
                }
            );
        }
        else
        {
            structure.CodeName = item.CodeName;
            structure.ObservedAt = structure.LastSeenAt = seenAt;
            structure.ContentHash = hash;
            structure.Details = details;
        }

        db.StructureChanges.Add(
            new StructureChange
            {
                GuildId = upload.GuildId,
                WarId = upload.WarId,
                StructureId = structureId,
                ObservedAt = seenAt,
                LastSeenAt = seenAt,
                UploadId = upload.UploadId,
                CodeName = item.CodeName,
                Details = details,
            }
        );
    }

    /// <summary>The details without the members that a workflow holds in its own
    /// tables.</summary>
    private string Details(JsonObject details)
    {
        var rest = details.DeepClone().AsObject();
        foreach (var member in workflows.ClaimedMembers)
            rest.Remove(member);
        return rest.ToJsonString();
    }

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "The upload {UploadId} of guild {GuildId} has {PinnedItems} pinned items, "
            + "{CurrentItems} of them of the current war"
    )]
    private static partial void LogSaved(
        ILogger logger,
        Guid uploadId,
        long guildId,
        int pinnedItems,
        int currentItems
    );
}
