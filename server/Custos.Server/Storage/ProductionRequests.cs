using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.Pins.Factories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Custos.Server.Storage;

/// <summary>The state of a production request.</summary>
public enum RequestState
{
    Open,
    Fulfilled,
    Cancelled,
}

/// <summary>A member who fulfilled full queues of a request. <paramref name="DiscordUserId"/> is
/// <c>null</c> for the uploads without a Discord user.</summary>
public sealed record RequestContributor(ulong? DiscordUserId, int Queues);

/// <summary>A production request of a guild, with the members who fulfilled its queues, most
/// queues first.</summary>
public sealed record RequestRecord(
    Guid RequestId,
    int War,
    string Category,
    string CodeName,
    int? Queues,
    int Done,
    int? Rank,
    RequestState State,
    DateTimeOffset CreatedAt,
    ulong CreatedBy,
    DateTimeOffset? ClosedAt,
    ulong? ClosedBy,
    IReadOnlyList<RequestContributor> Contributors,
    bool Indefinite = false
)
{
    /// <summary>The crates of one full queue of the item.</summary>
    public int QueueCrates => ProductionRequests.QueueCrates(Category);

    /// <summary>The done queues and the goal, for example <c>2/3 queues</c>, or <c>2 queues</c>
    /// without a goal.</summary>
    public string Progress =>
        Queues is { } goal
            ? FormattableString.Invariant($"{Done}/{goal} queues")
            : FormattableString.Invariant($"{Done} {(Done == 1 ? "queue" : "queues")}");
}

/// <summary>What a change of a request did, for the events.</summary>
public enum RequestChange
{
    Created,
    Updated,
    Counted,
    Fulfilled,
    Cancelled,
}

/// <summary>A change of a request, and the request after it. <paramref name="Batch"/> holds the
/// batch of <see cref="RequestChange.Counted"/> and <see cref="RequestChange.Fulfilled"/> by a
/// queue.</summary>
public sealed record RequestOutcome(
    RequestChange Change,
    RequestRecord Request,
    ProductionRequestBatch? Batch = null
);

/// <summary>
/// The production requests of a guild (issue #290). A request is a goal of full queues of one
/// item of the Mass Production Factory in the current war, or an indefinite request without a
/// goal. A full batch of the item from a first sighting after the creation counts as one queue.
/// A request closes when its queues are done, or when a member closes or cancels it. The server
/// keeps the batches that counted, with their member, and writes an audit line to the log for
/// each change of a member. After the commit of a change of a member, it publishes the events
/// of the change (<see cref="IRequestEvents"/>).
/// </summary>
public sealed partial class ProductionRequests(
    CustosDbContext db,
    WarRegistry wars,
    GameCatalog catalog,
    TimeProvider time,
    ILogger<ProductionRequests> logger,
    IRequestEvents? events = null
)
{
    private const string OpenState = "open";

    /// <summary>The open requests of the guild of an upload in its war, by code name, after the
    /// first full batch of the upload.</summary>
    private Dictionary<string, ProductionRequest>? _open;

    /// <summary>The crates of one full queue of a category of the Mass Production
    /// Factory.</summary>
    public static int QueueCrates(string category)
    {
        var version = FactoryVersions.MassProductionVersion;
        var index = version.Categories.ToList().FindIndex(c => c.Name == category);
        return index < 0 ? version.BatchSize : version.FullBatch(index);
    }

    /// <summary>The category and the code name of the Mass Production Factory item that the
    /// input names, or the reason why it names none or more than one. The input is a code name,
    /// or a part of a code name or a display name, as for <c>find_items</c>.</summary>
    public (string Category, string CodeName)? Resolve(string input, out string? refusal)
    {
        refusal = null;
        var items = Items();
        var exact = items
            .Where(i =>
                string.Equals(i.CodeName, input, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    catalog.DisplayName(i.CodeName),
                    input,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .ToList();
        if (exact.Count == 1)
            return exact[0];

        var matched = catalog.Match(input).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = items
            .Where(i =>
                matched.Contains(i.CodeName)
                || i.CodeName.Contains(input, StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
        if (found.Count == 1)
            return found[0];

        refusal =
            found.Count == 0
                ? $"No item of the Mass Production Factory matches \"{input}\"."
                : $"\"{input}\" matches more than one item of the Mass Production Factory: "
                    + string.Join(", ", found.Take(10).Select(i => i.CodeName))
                    + (found.Count > 10 ? ", ..." : "")
                    + ". Give the code name.";
        return null;
    }

    /// <summary>The items of the newest Mass Production Factory, with their category.</summary>
    private static IEnumerable<(string Category, string CodeName)> Items() =>
        FactoryVersions.MassProductionVersion.Categories.SelectMany(c =>
            c.Items.Select(i => (c.Name, i))
        );

    /// <summary>The requests of the guild in the current war, or <c>null</c> when no war is
    /// current. Without <paramref name="state"/>, all states. With <paramref name="member"/>,
    /// only the requests that the member fulfilled queues of. The open requests come first by
    /// rank. The requests without a rank share one place after the ranked requests, and the
    /// requests of one place come by the name of the item. Then come the closed requests, from
    /// the last closed.</summary>
    public async Task<IReadOnlyList<RequestRecord>?> ListAsync(
        long guildId,
        RequestState? state,
        ulong? member,
        CancellationToken cancellationToken
    )
    {
        if (await wars.CurrentAsync(cancellationToken) is not { } war)
            return null;

        var name = state is { } s ? Name(s) : null;
        var query = db
            .ProductionRequests.AsNoTracking()
            .Where(r =>
                r.GuildId == guildId && r.WarId == war.WarId && (name == null || r.State == name)
            );
        if (member is { } m)
        {
            var id = (long)m;
            query = query.Where(r =>
                db.ProductionRequestBatches.Any(b =>
                    b.GuildId == guildId && b.RequestId == r.RequestId && b.DiscordUserId == id
                )
            );
        }
        var rows = await query.ToListAsync(cancellationToken);
        var records = await RecordsAsync(guildId, war.WarNumber, rows, cancellationToken);
        return
        [
            .. records
                .OrderBy(r => r.State != RequestState.Open)
                .ThenBy(r => r.State == RequestState.Open ? r.Rank ?? int.MaxValue : 0)
                .ThenByDescending(r => r.ClosedAt)
                .ThenBy(r => catalog.DisplayName(r.CodeName), StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>One request of the guild, in any war, or <c>null</c>.</summary>
    public async Task<RequestRecord?> FindAsync(
        long guildId,
        Guid requestId,
        CancellationToken cancellationToken
    )
    {
        var row = await db
            .ProductionRequests.AsNoTracking()
            .SingleOrDefaultAsync(
                r => r.GuildId == guildId && r.RequestId == requestId,
                cancellationToken
            );
        return row is null ? null : await RecordAsync(row, cancellationToken);
    }

    /// <summary>Creates a request for the item in the current war, or changes the open request of
    /// the item: its goal and its rank. A goal of <c>null</c> makes the request indefinite: it
    /// counts the queues, and only a member closes it. A rank of <c>null</c> removes the rank. A
    /// goal at or below the done queues fulfils the request.</summary>
    public async Task<TargetResult<RequestOutcome>> SetAsync(
        long guildId,
        string item,
        int? queues,
        int? rank,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        if (queues < 1)
            return TargetResult<RequestOutcome>.Refused("An MPF order has 1 or more queues.");
        if (rank < 1)
            return TargetResult<RequestOutcome>.Refused("The rank must be 1 or more.");
        if (Resolve(item, out var refusal) is not { } found)
            return TargetResult<RequestOutcome>.Refused(refusal!);

        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await wars.CurrentAsync(cancellationToken) is not { } war)
            return TargetResult<RequestOutcome>.Refused(NoWar);

        var now = time.GetUtcNow();
        var userId = (long)actor.UserId;
        var row = await db.ProductionRequests.SingleOrDefaultAsync(
            r =>
                r.GuildId == guildId
                && r.WarId == war.WarId
                && r.CodeName == found.CodeName
                && r.State == OpenState,
            cancellationToken
        );
        RequestChange change;
        if (row is null)
        {
            change = RequestChange.Created;
            row = new ProductionRequest
            {
                GuildId = guildId,
                RequestId = Guid.CreateVersion7(now),
                WarId = war.WarId,
                Category = found.Category,
                CodeName = found.CodeName,
                Queues = queues,
                Indefinite = queues is null,
                Rank = rank,
                State = OpenState,
                CreatedAt = now,
                CreatedBy = userId,
                UpdatedAt = now,
                UpdatedBy = userId,
            };
            db.ProductionRequests.Add(row);
        }
        else
        {
            change = RequestChange.Updated;
            row.Queues = queues;
            row.Indefinite = queues is null;
            row.Rank = rank;
            row.UpdatedAt = now;
            row.UpdatedBy = userId;
            // A goal at or below the done queues fulfils the request. Without a goal, it stays.
            if (row.Done >= queues)
            {
                change = RequestChange.Fulfilled;
                Close(row, RequestState.Fulfilled, now, userId);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogChanged(logger, row.RequestId, guildId, Name(change), actor.UserId, actor.Origin);
        return await PublishAsync(
            guildId,
            new RequestOutcome(change, await RecordAsync(row, cancellationToken)),
            actor,
            now,
            cancellationToken
        );
    }

    /// <summary>Cancels an open request of the guild. The queues that counted stay.</summary>
    public Task<TargetResult<RequestOutcome>> CancelAsync(
        long guildId,
        Guid requestId,
        TargetActor actor,
        CancellationToken cancellationToken
    ) => EndAsync(guildId, requestId, RequestState.Cancelled, actor, cancellationToken);

    /// <summary>Closes an open request of the guild as fulfilled: its goal becomes the done
    /// queues. The server refuses a request without done queues: cancel it instead.</summary>
    public Task<TargetResult<RequestOutcome>> CloseAsync(
        long guildId,
        Guid requestId,
        TargetActor actor,
        CancellationToken cancellationToken
    ) => EndAsync(guildId, requestId, RequestState.Fulfilled, actor, cancellationToken);

    private async Task<TargetResult<RequestOutcome>> EndAsync(
        long guildId,
        Guid requestId,
        RequestState state,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await BeginAsync(guildId, cancellationToken);
        var row = await db.ProductionRequests.SingleOrDefaultAsync(
            r => r.GuildId == guildId && r.RequestId == requestId,
            cancellationToken
        );
        if (row is null)
            return TargetResult<RequestOutcome>.Refused(NoRequest);
        if (row.State != OpenState)
            return TargetResult<RequestOutcome>.Refused($"The MPF order is {row.State}.");
        if (state == RequestState.Fulfilled && row.Done == 0)
        {
            return TargetResult<RequestOutcome>.Refused(
                "The MPF order has no done queues. Cancel it instead."
            );
        }

        var now = time.GetUtcNow();
        row.UpdatedAt = now;
        row.UpdatedBy = (long)actor.UserId;
        if (state == RequestState.Fulfilled)
            row.Queues = row.Done;
        Close(row, state, now, (long)actor.UserId);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var change =
            state == RequestState.Fulfilled ? RequestChange.Fulfilled : RequestChange.Cancelled;
        LogChanged(logger, requestId, guildId, Name(change), actor.UserId, actor.Origin);
        return await PublishAsync(
            guildId,
            new RequestOutcome(change, await RecordAsync(row, cancellationToken)),
            actor,
            now,
            cancellationToken
        );
    }

    private async Task<TargetResult<RequestOutcome>> PublishAsync(
        long guildId,
        RequestOutcome outcome,
        TargetActor actor,
        DateTimeOffset time,
        CancellationToken cancellationToken
    )
    {
        if (events is not null)
            await events.PublishAsync(guildId, time, [outcome], actor.UserId, cancellationToken);
        return new(outcome, null);
    }

    /// <summary>
    /// Counts a new batch of an upload for the open request of its item, in the transaction of
    /// the upload, which holds the lock of the guild. Only a full batch of one item of a Mass
    /// Production Factory counts (the caller checks), with a first sighting after the creation
    /// of the request. The last queue fulfils the request. The result is <c>null</c> when the
    /// batch counts for no request.
    /// </summary>
    internal async Task<RequestOutcome?> CountAsync(
        Upload upload,
        int war,
        FactoryBatch batch,
        CancellationToken cancellationToken
    )
    {
        _open ??= await db
            .ProductionRequests.Where(r =>
                r.GuildId == upload.GuildId && r.WarId == upload.WarId && r.State == OpenState
            )
            .ToDictionaryAsync(r => r.CodeName, StringComparer.Ordinal, cancellationToken);
        if (
            batch.CodeName is null
            || !_open.TryGetValue(batch.CodeName, out var row)
            || row.State != OpenState
            || batch.StartedAt < row.CreatedAt
        )
            return null;

        var counted = new ProductionRequestBatch
        {
            GuildId = row.GuildId,
            RequestId = row.RequestId,
            StructureId = batch.StructureId,
            UserId = batch.UserId,
            StartedAt = batch.StartedAt,
            DiscordUserId = batch.DiscordUserId,
            Crates = batch.Crates,
            UploadId = batch.UploadId,
        };
        db.ProductionRequestBatches.Add(counted);
        if (batch.DiscordUserId is { } userId)
        {
            foreach (var category in (string?[])[null, row.Category])
            {
                await Leaderboard.AddPointsAsync(
                    db,
                    row.GuildId,
                    userId,
                    Leaderboard.BoardKey(LeaderboardBoard.Requests, category),
                    batch.Crates,
                    upload.ReceivedAt,
                    cancellationToken
                );
            }
        }
        row.Done++;
        var change = RequestChange.Counted;
        // An indefinite request (no goal) stays open.
        if (row.Done >= row.Queues)
        {
            change = RequestChange.Fulfilled;
            Close(row, RequestState.Fulfilled, upload.ReceivedAt, null);
        }

        // The batches of this upload are not saved yet: the context tracks them.
        var saved = await ContributorsAsync(row.GuildId, [row.RequestId], cancellationToken);
        List<RequestContributor> contributors =
        [
            .. saved.GetValueOrDefault(row.RequestId) ?? [],
            .. db
                .ProductionRequestBatches.Local.Where(b => b.RequestId == row.RequestId)
                .Select(b => new RequestContributor(Ulong(b.DiscordUserId), 1)),
        ];
        return new RequestOutcome(change, Record(row, war, Combine(contributors)), counted);
    }

    private static void Close(
        ProductionRequest row,
        RequestState state,
        DateTimeOffset at,
        long? userId
    )
    {
        row.State = Name(state);
        row.ClosedAt = at;
        row.ClosedBy = userId;
    }

    private async Task<RequestRecord> RecordAsync(
        ProductionRequest row,
        CancellationToken cancellationToken
    )
    {
        var war = await db
            .Wars.Where(w => w.WarId == row.WarId)
            .Select(w => w.WarNumber)
            .SingleAsync(cancellationToken);
        return (await RecordsAsync(row.GuildId, war, [row], cancellationToken))[0];
    }

    private async Task<List<RequestRecord>> RecordsAsync(
        long guildId,
        int war,
        List<ProductionRequest> rows,
        CancellationToken cancellationToken
    )
    {
        var contributors = await ContributorsAsync(
            guildId,
            [.. rows.Select(r => r.RequestId)],
            cancellationToken
        );
        return
        [
            .. rows.Select(r => Record(r, war, contributors.GetValueOrDefault(r.RequestId) ?? [])),
        ];
    }

    /// <summary>The saved contributors of each request.</summary>
    private async Task<Dictionary<Guid, List<RequestContributor>>> ContributorsAsync(
        long guildId,
        List<Guid> requestIds,
        CancellationToken cancellationToken
    ) =>
        (
            await db
                .ProductionRequestBatches.AsNoTracking()
                .Where(b => b.GuildId == guildId && requestIds.Contains(b.RequestId))
                .GroupBy(b => new { b.RequestId, b.DiscordUserId })
                .Select(g => new
                {
                    g.Key.RequestId,
                    g.Key.DiscordUserId,
                    Queues = g.Count(),
                })
                .ToListAsync(cancellationToken)
        )
            .GroupBy(c => c.RequestId)
            .ToDictionary(
                g => g.Key,
                g =>
                    Combine([
                        .. g.Select(c => new RequestContributor(Ulong(c.DiscordUserId), c.Queues)),
                    ])
            );

    /// <summary>One entry for each member, most queues first.</summary>
    private static List<RequestContributor> Combine(List<RequestContributor> contributors) =>
        [
            .. contributors
                .GroupBy(c => c.DiscordUserId)
                .Select(g => new RequestContributor(g.Key, g.Sum(c => c.Queues)))
                .OrderByDescending(c => c.Queues)
                .ThenBy(c => c.DiscordUserId is null)
                .ThenBy(c => c.DiscordUserId),
        ];

    private static RequestRecord Record(
        ProductionRequest row,
        int war,
        IReadOnlyList<RequestContributor> contributors
    ) =>
        new(
            row.RequestId,
            war,
            row.Category,
            row.CodeName,
            row.Queues,
            row.Done,
            row.Rank,
            Enum.Parse<RequestState>(row.State, ignoreCase: true),
            row.CreatedAt,
            (ulong)row.CreatedBy,
            row.ClosedAt,
            Ulong(row.ClosedBy),
            contributors,
            row.Indefinite
        );

    private static ulong? Ulong(long? id) => id is { } value ? (ulong)value : null;

    /// <summary>A transaction with the advisory lock of the guild, which an upload also holds.
    /// Thus the changes of the requests and the counted batches of one guild come one after the
    /// other.</summary>
    private async Task<IDbContextTransaction> BeginAsync(
        long guildId,
        CancellationToken cancellationToken
    )
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({guildId})",
            cancellationToken
        );
        return transaction;
    }

    internal static string Name(RequestState state) => state.ToString().ToLowerInvariant();

    private static string Name(RequestChange change) => change.ToString().ToLowerInvariant();

    private const string NoWar = "No war is current.";

    /// <summary>The refusal of an unknown request. People call a request an MPF order.</summary>
    internal const string NoRequest = "The guild has no MPF order with this ID.";

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: production request {RequestId} in guild {GuildId}: {Action} by user "
            + "{UserId} through {Origin}"
    )]
    private static partial void LogChanged(
        ILogger logger,
        Guid requestId,
        long guildId,
        string action,
        ulong userId,
        string origin
    );
}
