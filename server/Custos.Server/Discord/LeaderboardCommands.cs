using System.Globalization;
using Custos.Server.Storage;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Discord;

public sealed partial class CustosCommands
{
    /// <summary>
    /// <c>/custos leaderboard</c>: the members ranked by their points (issue #152). The reply is
    /// ephemeral, with the row of the caller. With <c>public</c>, the board is the response in the
    /// channel, without the row of the caller. The mentions do not notify.
    /// </summary>
    [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
    [SubSlashCommand("leaderboard", "Show the members ranked by their points")]
    public async Task<InteractionMessageProperties> LeaderboardAsync(
        [SlashCommandParameter(
            Name = "period",
            Description = "War: the current war. Week: the last 7 days. All: all wars."
        )]
            LeaderboardPeriod period = LeaderboardPeriod.War,
        [SlashCommandParameter(Name = "public", Description = "Post the board in the channel")]
            bool inChannel = false
    )
    {
        var result = await leaderboard.GetAsync(
            Context.Interaction.GuildId!.Value,
            period,
            Context.User.Id,
            CancellationToken.None
        );
        if (result.Standings is not { } standings)
            return Reply(result.Refusal!);

        var text = LeaderboardReplies.Text(standings, withCaller: !inChannel);
        return inChannel
            ? new InteractionMessageProperties()
                .WithContent(text)
                .WithAllowedMentions(AllowedMentionsProperties.None)
            : Reply(text);
    }
}

/// <summary>The text of the leaderboard in Discord. Each member is a mention.</summary>
public static class LeaderboardReplies
{
    public static string Text(Standings standings, bool withCaller)
    {
        var title = standings.Period switch
        {
            LeaderboardPeriod.War => $"The leaderboard of war {standings.WarNumber}",
            LeaderboardPeriod.Week =>
                $"The leaderboard of the last 7 days of war {standings.WarNumber}",
            _ => "The leaderboard of all time",
        };
        if (standings.Rows.Count == 0)
            return $"{title}: no member has points.";

        List<string> lines =
        [
            $"{title}: {Number(standings.Members)} "
                + (standings.Members == 1 ? "member has points." : "members have points."),
            .. standings.Rows.Select(r => Line(r, standings.Period)),
        ];
        if (withCaller && standings.Caller is { } caller)
            lines.AddRange(["…", Line(caller, standings.Period)]);
        return string.Join('\n', lines);
    }

    /// <summary>One row. The rank is bold, because Discord makes a list of <c>1.</c> and gives
    /// each item a new number.</summary>
    public static string Line(LeaderboardRow row, LeaderboardPeriod period) =>
        $"**{Number(row.Rank)}** <@{row.UserId}> {Points(row.Points)}"
        + (period == LeaderboardPeriod.All ? "" : $" ({Number(row.TotalPoints)} all time)");

    private static string Points(long points) =>
        $"{Number(points)} {(points == 1 ? "point" : "points")}";

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
