using Custos.Server.Discord;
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

/// <summary>One member on the leaderboard: the points of the period and the all-time points.
/// Equal points share a rank (1, 1, 3).</summary>
public sealed record LeaderboardRow(int Rank, ulong UserId, long Points, long TotalPoints);

/// <summary>The top rows, and the row of the caller when it is not in the top rows.
/// <paramref name="WarNumber"/> is null for <see cref="LeaderboardPeriod.All"/>.
/// <paramref name="Members"/> is the number of members with points in the period.</summary>
public sealed record Standings(
    LeaderboardPeriod Period,
    int? WarNumber,
    IReadOnlyList<LeaderboardRow> Rows,
    LeaderboardRow? Caller,
    int Members
);

/// <summary>The leaderboard, or the reason why the server refused it.</summary>
public sealed record LeaderboardResult(Standings? Standings, string? Refusal);

/// <summary>
/// The leaderboard of a guild (issue #152): the members ranked by their points. Each source of
/// points adds to <see cref="MemberPoints"/>, which keeps the all-time points of each member, and
/// keeps its own rows for the points of a war or a week. The source is the upload: one point for
/// each stockpile that it made newer (<see cref="Upload.StockpilesRefreshed"/>). The setting
/// <see cref="LeaderboardSettings.Enabled"/> turns the board on or off.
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

    public async Task<LeaderboardResult> GetAsync(
        ulong guildId,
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
        var totals = await db
            .MemberPoints.AsNoTracking()
            .Where(p => p.GuildId == id)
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

            var uploads = db.Uploads.Where(u =>
                u.GuildId == id
                && u.WarId == war.WarId
                && u.DiscordUserId != null
                && u.StockpilesRefreshed > 0
            );
            if (period == LeaderboardPeriod.Week)
            {
                var since = time.GetUtcNow() - Week;
                uploads = uploads.Where(u => u.ReceivedAt >= since);
            }
            scores = await uploads
                .GroupBy(u => u.DiscordUserId!.Value)
                .Select(g => new Score(
                    g.Key,
                    g.Sum(u => (long)u.StockpilesRefreshed),
                    g.Max(u => u.ReceivedAt)
                ))
                .ToListAsync(cancellationToken);
        }

        // In a shared rank, the member with the earlier last upload comes first.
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
                rows.Count
            ),
            null
        );
    }

    private sealed record Score(long UserId, long Points, DateTimeOffset LastEarnedAt);
}
