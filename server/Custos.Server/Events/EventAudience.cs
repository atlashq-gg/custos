using System.Globalization;
using Custos.Server.Discord;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Events;

/// <summary>A guild that gets the events of an upload, with the policy of its events.</summary>
internal sealed record EventReader(long GuildId, EventPolicy Policy)
{
    public string Id => EventAudience.Id(GuildId);
}

/// <summary>The guilds that read the records of an upload, and the labels that each sees.</summary>
internal sealed class Audience(
    long origin,
    int war,
    IReadOnlyList<EventReader> readers,
    IReadOnlyDictionary<(long GuildId, Guid StructureId), string> labels
)
{
    /// <summary>The guild of the upload.</summary>
    public long Origin => origin;

    public string OriginId => EventAudience.Id(origin);

    /// <summary>The number of the war of the upload.</summary>
    public int War => war;

    /// <summary>The guild of the upload, then each guild in its
    /// <c>Sharing.ReadGuildIds</c>.</summary>
    public IReadOnlyList<EventReader> Readers => readers;

    /// <summary>The label of the reader guild when it has its own record, else the label of the
    /// guild of the upload, as in <see cref="GuildRecords"/>.</summary>
    public string Label(EventReader reader, Guid structureId) =>
        labels.GetValueOrDefault((reader.GuildId, structureId)) ?? labels[(origin, structureId)];
}

/// <summary>
/// Finds the audience of the events of an upload, for each pin workflow. Each guild that can read
/// the records of the upload gets its own event: the guild of the upload, and each guild in its
/// <c>Sharing.ReadGuildIds</c>. The policy of an event holds the read roles of that guild.
/// </summary>
internal sealed partial class EventAudience(
    CustosDbContext db,
    GuildSettingsStore settings,
    ServerMetrics metrics,
    ILogger<EventAudience> logger
)
{
    /// <summary>Finds the audience of the changes of <paramref name="structureIds"/>, and gives it
    /// to <paramref name="publish"/>. A failure does not fail the upload, which is already
    /// committed. The metrics count it.</summary>
    public async Task PublishAsync(
        Upload upload,
        IEnumerable<Guid> structureIds,
        Func<Audience, Task> publish,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await publish(await FindAsync(upload, [.. structureIds.Distinct()], cancellationToken));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            metrics.Event(EventOutcome.Failed);
            LogFailed(logger, e, upload.UploadId);
        }
    }

    private async Task<Audience> FindAsync(
        Upload upload,
        List<Guid> structureIds,
        CancellationToken cancellationToken
    )
    {
        var origin = upload.GuildId;
        var originSettings = await settings.GetAsync((ulong)origin, cancellationToken);
        var readers = new Dictionary<long, GuildSettings> { [origin] = originSettings };
        foreach (var guild in originSettings.Sharing.ReadGuildIds)
            readers[(long)guild] = await settings.GetAsync(guild, cancellationToken);
        var guilds = readers.Keys.ToList();

        var labels = await db
            .Structures.AsNoTracking()
            .Where(s =>
                guilds.Contains(s.GuildId)
                && s.WarId == upload.WarId
                && structureIds.Contains(s.StructureId)
            )
            .ToDictionaryAsync(
                s => (s.GuildId, s.StructureId),
                s => s.Label ?? s.GeneratedLabel ?? s.CodeName,
                cancellationToken
            );
        var war = await db
            .Wars.Where(w => w.WarId == upload.WarId)
            .Select(w => w.WarNumber)
            .SingleAsync(cancellationToken);

        return new Audience(
            origin,
            war,
            [
                .. readers.Select(r => new EventReader(
                    r.Key,
                    new EventPolicy(Id(r.Key), [.. r.Value.Access.ReadRoleIds.Select(Id)])
                )),
            ],
            labels
        );
    }

    public static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The events of the upload {UploadId} were not published"
    )]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid uploadId);
}
