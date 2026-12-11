using System.Globalization;
using Custos.Server.Storage;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Discord;

/// <summary>The production categories as a choice of a command. Each name is a name of <see
/// cref="Leaderboard.Categories"/> without spaces.</summary>
public enum LeaderboardCategory
{
    [SlashCommandChoice(Name = "Small Arms")]
    SmallArms,

    [SlashCommandChoice(Name = "Heavy Arms")]
    HeavyArms,

    [SlashCommandChoice(Name = "Heavy Ammunition")]
    HeavyAmmunition,

    Utility,
    Supplies,
    Medical,
    Uniforms,
    Vehicles,
    Structures,
}

public sealed partial class CustosCommands
{
    /// <summary>
    /// <c>/custos leaderboard</c>: the members ranked by their points (issues #152 and #289). The
    /// reply is ephemeral, with the row of the caller. With <c>public</c>, the board is the
    /// response in the channel, without the row of the caller. The mentions do not notify.
    /// </summary>
    [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
    [SubSlashCommand("leaderboard", "Show the members ranked by their points")]
    public async Task<InteractionMessageProperties> LeaderboardAsync(
        [SlashCommandParameter(
            Name = "period",
            Description = "War: the current war. Week: the last 7 days. All: all wars."
        )]
            LeaderboardPeriod period = LeaderboardPeriod.War,
        [SlashCommandParameter(
            Name = "board",
            Description = "Uploads: stockpiles. Production: factory crates. "
                + "Requests: crates of MPF orders."
        )]
            LeaderboardBoard board = LeaderboardBoard.Uploads,
        [SlashCommandParameter(
            Name = "category",
            Description = "Only for the production and requests boards: one production category"
        )]
            LeaderboardCategory? category = null,
        [SlashCommandParameter(Name = "public", Description = "Post the board in the channel")]
            bool inChannel = false
    )
    {
        if (category is not null && board == LeaderboardBoard.Uploads)
            return Reply("A category needs the production or the requests board.");

        var result = await leaderboard.GetAsync(
            Context.Interaction.GuildId!.Value,
            board,
            category is { } c ? Leaderboard.Category(c.ToString()) : null,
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
        var name = standings.Board switch
        {
            LeaderboardBoard.Production => standings.Category is { } category
                ? $"{category} production leaderboard"
                : "production leaderboard",
            LeaderboardBoard.Requests => standings.Category is { } category
                ? $"{category} MPF order leaderboard"
                : "MPF order leaderboard",
            _ => "leaderboard",
        };
        var title = standings.Period switch
        {
            LeaderboardPeriod.War => $"The {name} of war {standings.WarNumber}",
            LeaderboardPeriod.Week => $"The {name} of the last 7 days of war {standings.WarNumber}",
            _ => $"The {name} of all time",
        };
        if (standings.Rows.Count == 0)
            return $"{title}: no member has points.";

        List<string> lines =
        [
            $"{title}: {Number(standings.Members)} "
                + (standings.Members == 1 ? "member has points." : "members have points."),
            .. standings.Rows.Select(r => Line(r, standings)),
        ];
        if (withCaller && standings.Caller is { } caller)
            lines.AddRange(["…", Line(caller, standings)]);
        return string.Join('\n', lines);
    }

    /// <summary>One row. The rank is bold, because Discord makes a list of <c>1.</c> and gives
    /// each item a new number. The points of the production and requests boards are
    /// crates.</summary>
    public static string Line(LeaderboardRow row, Standings standings)
    {
        var unit = standings.Board == LeaderboardBoard.Uploads ? "point" : "crate";
        return $"**{Number(row.Rank)}** <@{row.UserId}> {Count(row.Points, unit)}"
            + (
                standings.Period == LeaderboardPeriod.All
                    ? ""
                    : $" ({Number(row.TotalPoints)} all time)"
            );
    }

    private static string Count(long value, string unit) =>
        $"{Number(value)} {unit}{(value == 1 ? "" : "s")}";

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
