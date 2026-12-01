using System.ComponentModel;
using System.Globalization;
using Custos.Server.Discord;
using Custos.Server.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Custos.Server.Mcp;

/// <summary>One member on the leaderboard. The user ID is a Discord user ID. The name is null
/// when Discord does not give it.</summary>
public sealed record LeaderboardEntry(
    int Rank,
    string UserId,
    string? UserName,
    long Points,
    long TotalPoints
);

/// <summary>The leaderboard in a tool result. <paramref name="You"/> is the row of the caller
/// when it is not in <paramref name="Items"/>.</summary>
public sealed record LeaderboardList(
    string Period,
    int? War,
    IReadOnlyList<LeaderboardEntry> Items,
    LeaderboardEntry? You,
    int Total
);

/// <summary>The tool of the leaderboard (issue #152). It calls <see cref="Leaderboard"/>, which
/// holds the rules.</summary>
[McpServerToolType]
public sealed class LeaderboardTools(
    McpCallContext context,
    IServiceProvider services,
    Leaderboard leaderboard,
    MemberNames members
) : McpTools(context, services)
{
    [McpServerTool(
        Name = "get_leaderboard",
        Title = "Get the leaderboard",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The members of the guild ranked by their points. A member gets points for activity: an "
            + "upload gives one point for each stockpile that it updates. Each row has the rank, "
            + "the Discord user ID, the name of the user, the points of the period, and the "
            + "all-time points. Equal points share a rank. The top 10, and your own row in you "
            + "when you are not in the top 10."
    )]
    public Task<CallToolResult> GetLeaderboard(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description(
            "war (default): the current war. week: the last 7 days of the current war. all: all "
                + "wars."
        )]
            string period = "war",
        CancellationToken cancellationToken = default
    ) => RunAsync("get_leaderboard", async () =>
        {
            var result = await leaderboard.GetAsync(
                Context.GuildId!.Value,
                ParsePeriod(period),
                Context.CallerId,
                cancellationToken
            );
            var board = result.Standings ?? throw new McpException(result.Refusal!);
            var rows = board.Caller is { } caller ? [.. board.Rows, caller] : board.Rows;
            var names = await members.GetAsync(
                Context.GuildId!.Value,
                rows.Select(r => r.UserId),
                cancellationToken
            );
            return new LeaderboardList(
                period.ToLowerInvariant(),
                board.WarNumber,
                [.. board.Rows.Select(r => Entry(r, names))],
                board.Caller is { } you ? Entry(you, names) : null,
                board.Members
            );
        });

    private static LeaderboardPeriod ParsePeriod(string period) =>
        period.ToLowerInvariant() switch
        {
            "war" => LeaderboardPeriod.War,
            "week" => LeaderboardPeriod.Week,
            "all" => LeaderboardPeriod.All,
            _ => throw new McpException("period must be war, week, or all."),
        };

    private static LeaderboardEntry Entry(
        LeaderboardRow row,
        IReadOnlyDictionary<ulong, string?> names
    ) =>
        new(
            row.Rank,
            row.UserId.ToString(CultureInfo.InvariantCulture),
            names[row.UserId],
            row.Points,
            row.TotalPoints
        );
}
