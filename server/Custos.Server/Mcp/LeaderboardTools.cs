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
    string Board,
    string? Category,
    string Period,
    int? War,
    IReadOnlyList<LeaderboardEntry> Items,
    LeaderboardEntry? You,
    int Total
);

/// <summary>The tool of the leaderboards (issues #152 and #289). It calls <see
/// cref="Leaderboard"/>, which holds the rules.</summary>
[McpServerToolType]
public sealed class LeaderboardTools(
    McpCallContext context,
    IServiceProvider services,
    Leaderboard leaderboard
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
        "The members of the guild ranked by their points on a board. uploads (default): an upload "
            + "gives one point for each stockpile that it updates. production: one point for each "
            + "crate of a batch at a factory, when Custos first sees the batch. requests: one "
            + "point for each crate of a full queue that counts for a production request. With "
            + "production and requests, category limits the board to one production category. "
            + "Each row has the rank, the Discord user ID, the name of the user, the points of the "
            + "period, and the all-time points. Equal points share a rank. The top 10, and your "
            + "own row in you when you are not in the top 10."
    )]
    public Task<CallToolResult> GetLeaderboard(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description(
            "war (default): the current war. week: the last 7 days of the current war. all: all "
                + "wars."
        )]
            string period = "war",
        [Description("uploads (default), production, or requests.")] string board = "uploads",
        [Description(
            "Only with the boards production and requests: a category, for example Small Arms or "
                + "Vehicles."
        )]
            string? category = null,
        CancellationToken cancellationToken = default
    ) => RunAsync("get_leaderboard", async () =>
        {
            var source = ParseBoard(board);
            var name = ParseCategory(source, category);
            var result = await leaderboard.GetAsync(
                Context.GuildId!.Value,
                source,
                name,
                ParsePeriod(period),
                Context.CallerId,
                cancellationToken
            );
            var standings = result.Standings ?? throw new McpException(result.Refusal!);
            var rows = standings.Caller is { } caller
                ? [.. standings.Rows, caller]
                : standings.Rows;
            var names = await Members.GetAsync(
                Context.GuildId!.Value,
                rows.Select(r => r.UserId),
                cancellationToken
            );
            return new LeaderboardList(
                board.ToLowerInvariant(),
                name,
                period.ToLowerInvariant(),
                standings.WarNumber,
                [.. standings.Rows.Select(r => Entry(r, names))],
                standings.Caller is { } you ? Entry(you, names) : null,
                standings.Members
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

    private static LeaderboardBoard ParseBoard(string board) =>
        board.ToLowerInvariant() switch
        {
            "uploads" => LeaderboardBoard.Uploads,
            "production" => LeaderboardBoard.Production,
            "requests" => LeaderboardBoard.Requests,
            _ => throw new McpException("board must be uploads, production, or requests."),
        };

    /// <summary>The name of the category, or <c>null</c> without a category.</summary>
    private static string? ParseCategory(LeaderboardBoard board, string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return null;
        if (board == LeaderboardBoard.Uploads)
            throw new McpException("category needs the board production or requests.");
        return Leaderboard.Category(category)
            ?? throw new McpException(
                $"category must be one of: {string.Join(", ", Leaderboard.Categories)}."
            );
    }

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
