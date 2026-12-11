using Custos.Server.Discord;
using Custos.Server.Pins.Factories;
using Microsoft.EntityFrameworkCore;

namespace Custos.Server.Storage;

/// <summary>The period of the leaderboard.</summary>
public enum LeaderboardPeriod
{
    /// <summary>The current war.</summary>
    War,

    /// <summary>The last 7 days of the current war.</summary>
    Week,

    /// <summary>All wars.</summary>
    All,
}

/// <summary>The source of the points of a leaderboard.</summary>
public enum LeaderboardBoard
{
    /// <summary>One point for each stockpile that an upload made newer.</summary>
    Uploads,

    /// <summary>One point for each crate of a batch at a factory.</summary>
    Production,

    /// <summary>One point for each crate of a full queue that counts for a production request
    /// (issue #290).</summary>
    Requests,
}

/// <summary>One member on the leaderboard: the points of the period and the all-time points.
/// Equal points share a rank (1, 1, 3).</summary>
public sealed record LeaderboardRow(int Rank, ulong UserId, long Points, long TotalPoints);

/// <summary>The top rows, and the row of the caller when it is not in the top rows.
/// <paramref name="WarNumber"/> is null for <see cref="LeaderboardPeriod.All"/>.
/// <paramref name="Members"/> is the number of members with points in the period.
/// <paramref name="Category"/> is the production category of the board, or null.</summary>
public sealed record Standings(
    LeaderboardPeriod Period,
    int? WarNumber,
    IReadOnlyList<LeaderboardRow> Rows,
    LeaderboardRow? Caller,
    int Members,
    LeaderboardBoard Board = LeaderboardBoard.Uploads,
    string? Category = null
);

/// <summary>The leaderboard, or the reason why the server refused it.</summary>
public sealed record LeaderboardResult(Standings? Standings, string? Refusal);

/// <summary>
/// The leaderboards of a guild (issues #152 and #289): the members ranked by their points. Each
/// board has a source of points. <see cref="MemberPoints"/> keeps the all-time points of each
/// member on each board, and the points of a war or a week come from the rows of the source. The
/// upload board gives one point for each stockpile that an upload made newer (<see
/// cref="Upload.StockpilesRefreshed"/>). The production board gives one point for each crate of an
/// batch at a factory (<see cref="FactoryBatch"/>), at its first sighting, also for each category.
/// The setting <see cref="LeaderboardSettings.Enabled"/> turns the boards on or off.
/// </summary>
public sealed class Leaderboard(
    CustosDbContext db,
    WarRegistry wars,
    GuildSettingsStore settings,
    TimeProvider time
)
{
    /// <summary>The number of top rows.</summary>
    public const int Size = 10;

    /// <summary>The length of <see cref="LeaderboardPeriod.Week"/>.</summary>
    public static readonly TimeSpan Week = TimeSpan.FromDays(7);

    /// <summary>The production categories of all factory versions.</summary>
    public static IReadOnlyList<string> Categories { get; } =
    [.. FactoryVersions.All.SelectMany(v => v.Categories).Select(c => c.Name).Distinct()];

    /// <summary>The key of a board in <see cref="MemberPoints.Board"/>: <c>uploads</c>,
    /// <c>production</c>, or <c>requests</c>, and for the last two, <c>/</c> and the category
    /// when there is one.</summary>
    public static string BoardKey(LeaderboardBoard board, string? category)
    {
        var name = board.ToString().ToLowerInvariant();
        return board == LeaderboardBoard.Uploads || category is null ? name : $"{name}/{category}";
    }

    /// <summary>The category with the name, without regard to case and spaces, or
    /// <c>null</c>.</summary>
    public static string? Category(string name) =>
        Categories.FirstOrDefault(c => Compact(c) == Compact(name));

    /// <summary>Adds points to the all-time points of a member on a board. The lock of the guild
    /// of an upload orders the changes.</summary>
    public static async Task AddPointsAsync(
        CustosDbContext db,
        long guildId,
        long userId,
        string board,
        long points,
        DateTimeOffset at,
        CancellationToken cancellationToken
    )
    {
        var row = await db.MemberPoints.FindAsync([guildId, userId, board], cancellationToken);
        if (row is null)
        {
            row = new MemberPoints
            {
                GuildId = guildId,
                DiscordUserId = userId,
                Board = board,
            };
            db.MemberPoints.Add(row);
        }
        row.Points += points;
        row.LastEarnedAt = at;
    }

    /// <summary>The standings of a board. <paramref name="category"/> is a name of <see
    /// cref="Categories"/>, only for the production and the requests boards.</summary>
    public async Task<LeaderboardResult> GetAsync(
        ulong guildId,
        LeaderboardBoard board,
        string? category,
        LeaderboardPeriod period,
        ulong? callerId,
        CancellationToken cancellationToken
    )
    {
        if (!(await settings.GetAsync(guildId, cancellationToken)).Leaderboard.Enabled)
        {
            return new(
                null,
                "The leaderboard is off in this guild. An administrator can turn it on in the "
                    + "guild settings."
            );
        }

        var id = (long)guildId;
        var key = BoardKey(board, category);
        var totals = await db
            .MemberPoints.AsNoTracking()
            .Where(p => p.GuildId == id && p.Board == key)
            .ToDictionaryAsync(p => p.DiscordUserId, cancellationToken);

        List<Score> scores;
        int? warNumber = null;
        if (period == LeaderboardPeriod.All)
        {
            scores =
            [
                .. totals.Values.Select(p => new Score(p.DiscordUserId, p.Points, p.LastEarnedAt)),
            ];
        }
        else
        {
            if (await wars.CurrentAsync(cancellationToken) is not { } war)
                return new(null, "No war is current.");
            warNumber = war.WarNumber;
            DateTimeOffset? since =
                period == LeaderboardPeriod.Week ? time.GetUtcNow() - Week : null;
            scores = board switch
            {
                LeaderboardBoard.Production => await ProductionAsync(
                    id,
                    war.WarId,
                    since,
                    category,
                    cancellationToken
                ),
                LeaderboardBoard.Requests => await RequestsAsync(
                    id,
                    war.WarId,
                    since,
                    category,
                    cancellationToken
                ),
                _ => await UploadsAsync(id, war.WarId, since, cancellationToken),
            };
        }

        // In a shared rank, the member with the earlier last points comes first.
        var ordered = scores
            .OrderByDescending(s => s.Points)
            .ThenBy(s => s.LastEarnedAt)
            .ThenBy(s => s.UserId)
            .ToList();
        var rows = new List<LeaderboardRow>(ordered.Count);
        foreach (var (score, index) in ordered.Select((s, i) => (s, i)))
        {
            var rank =
                index > 0 && score.Points == ordered[index - 1].Points
                    ? rows[index - 1].Rank
                    : index + 1;
            var total = totals.GetValueOrDefault(score.UserId)?.Points ?? score.Points;
            rows.Add(new LeaderboardRow(rank, (ulong)score.UserId, score.Points, total));
        }

        return new(
            new Standings(
                period,
                warNumber,
                rows.Take(Size).ToList(),
                rows.Skip(Size).FirstOrDefault(r => r.UserId == callerId),
                rows.Count,
                board,
                category
            ),
            null
        );
    }

    private Task<List<Score>> UploadsAsync(
        long guildId,
        Guid warId,
        DateTimeOffset? since,
        CancellationToken cancellationToken
    ) =>
        db
            .Uploads.Where(u =>
                u.GuildId == guildId
                && u.WarId == warId
                && u.DiscordUserId != null
                && u.StockpilesRefreshed > 0
                && (since == null || u.ReceivedAt >= since)
            )
            .GroupBy(u => u.DiscordUserId!.Value)
            .Select(g => new Score(
                g.Key,
                g.Sum(u => (long)u.StockpilesRefreshed),
                g.Max(u => u.ReceivedAt)
            ))
            .ToListAsync(cancellationToken);

    private Task<List<Score>> ProductionAsync(
        long guildId,
        Guid warId,
        DateTimeOffset? since,
        string? category,
        CancellationToken cancellationToken
    ) =>
        db
            .FactoryBatches.Where(o =>
                o.GuildId == guildId
                && o.WarId == warId
                && o.DiscordUserId != null
                && (since == null || o.StartedAt >= since)
                && (category == null || o.Category == category)
            )
            .GroupBy(o => o.DiscordUserId!.Value)
            .Select(g => new Score(g.Key, g.Sum(o => (long)o.Crates), g.Max(o => o.StartedAt)))
            .ToListAsync(cancellationToken);

    /// <summary>The crates of the full queues that counted for the requests of the war, by the
    /// first sighting of the batch.</summary>
    private Task<List<Score>> RequestsAsync(
        long guildId,
        Guid warId,
        DateTimeOffset? since,
        string? category,
        CancellationToken cancellationToken
    ) =>
        db
            .ProductionRequestBatches.Join(
                db.ProductionRequests,
                b => new { b.GuildId, b.RequestId },
                r => new { r.GuildId, r.RequestId },
                (b, r) => new { Batch = b, Request = r }
            )
            .Where(x =>
                x.Batch.GuildId == guildId
                && x.Request.WarId == warId
                && x.Batch.DiscordUserId != null
                && (since == null || x.Batch.StartedAt >= since)
                && (category == null || x.Request.Category == category)
            )
            .GroupBy(x => x.Batch.DiscordUserId!.Value)
            .Select(g => new Score(
                g.Key,
                g.Sum(x => (long)x.Batch.Crates),
                g.Max(x => x.Batch.StartedAt)
            ))
            .ToListAsync(cancellationToken);

    private static string Compact(string value) =>
        value.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    private sealed record Score(long UserId, long Points, DateTimeOffset LastEarnedAt);
}
