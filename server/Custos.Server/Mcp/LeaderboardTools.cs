using System.ComponentModel;
using System.Globalization;
using Custos.Server.Discord;
using Custos.Server.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Custos.Server.Mcp;

/// <summary>One member on the leaderboard. The user ID is a Discord user ID.</summary>
public sealed record LeaderboardEntry(int Rank, string UserId, long Points, long TotalPoints);

/// <summary>The leaderboard in a tool result. <paramref name="You"/> is the row of the caller
/// when it is not in <paramref name="Items"/>.</summary>
public sealed record LeaderboardList(
    string Period,
    int? War,
    IReadOnlyList<LeaderboardEntry> Items,
    LeaderboardEntry? You,
    int Total
);

/// <summary>The tool of the upload leaderboard (issue #152). It calls
/// <see cref="UploadLeaderboard"/>, which holds the rules.</summary>
[McpServerToolType]
public sealed class LeaderboardTools(
    McpCallContext context,
    IServiceProvider services,
    UploadLeaderboard leaderboard
) : McpTools(context, services)
{
    [McpServerTool(
        Name = "get_upload_leaderboard",
        Title = "Get the upload leaderboard",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The members of the guild ranked by their upload points. An upload gives one point for "
            + "each stockpile that it updates. Each row has the rank, the Discord user, the points "
            + "of the period, and the all-time points. Equal points share a rank. The top 10, and "
            + "your own row in you when you are not in the top 10."
    )]
    public Task<CallToolResult> GetUploadLeaderboard(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description(
            "war (default): the current war. week: the last 7 days of the current war. all: all "
                + "wars."
        )]
            string period = "war",
        CancellationToken cancellationToken = default
    ) => RunAsync("get_upload_leaderboard", async () =>
        {
            var result = await leaderboard.GetAsync(
                Context.GuildId!.Value,
                ParsePeriod(period),
                Context.CallerId,
                cancellationToken
            );
            var board = result.Board ?? throw new McpException(result.Refusal!);
            return new LeaderboardList(
                period.ToLowerInvariant(),
                board.WarNumber,
                [.. board.Rows.Select(Entry)],
                board.Caller is { } caller ? Entry(caller) : null,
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

    private static LeaderboardEntry Entry(LeaderboardRow row) =>
        new(
            row.Rank,
            row.UserId.ToString(CultureInfo.InvariantCulture),
            row.Points,
            row.TotalPoints
        );
}
