using Custos.Server.Discord;
using Custos.Server.Storage;

namespace Custos.Server.Tests.Discord;

public sealed class LeaderboardRepliesTests
{
    private static readonly LeaderboardRow First = new(1, 400000000000000001, 12, 40);
    private static readonly LeaderboardRow Second = new(1, 400000000000000002, 12, 12);
    private static readonly LeaderboardRow Caller = new(14, 400000000000000003, 1, 1);

    private static readonly Standings War = new(
        LeaderboardPeriod.War,
        142,
        [First, Second],
        Caller,
        14
    );

    [Test]
    public void Board_of_a_war_gives_the_ranks_as_mentions_and_the_caller_row()
    {
        Assert.That(
            LeaderboardReplies.Text(War, withCaller: true),
            Is.EqualTo(
                """
                The leaderboard of war 142: 14 members have points.
                **1** <@400000000000000001> 12 points (40 all time)
                **1** <@400000000000000002> 12 points (12 all time)
                …
                **14** <@400000000000000003> 1 point (1 all time)
                """.ReplaceLineEndings("\n")
            )
        );
    }

    [Test]
    public void Board_in_the_channel_has_no_caller_row() =>
        Assert.That(LeaderboardReplies.Text(War, withCaller: false), Does.Not.Contain("…"));

    [Test]
    public void Board_of_all_time_gives_one_column_of_points() =>
        Assert.That(
            LeaderboardReplies.Text(
                new Standings(LeaderboardPeriod.All, null, [First with { Points = 40 }], null, 1),
                withCaller: true
            ),
            Is.EqualTo(
                """
                The leaderboard of all time: 1 member has points.
                **1** <@400000000000000001> 40 points
                """.ReplaceLineEndings("\n")
            )
        );

    [Test]
    public void Production_board_of_a_category_counts_crates() =>
        Assert.That(
            LeaderboardReplies.Text(
                War with
                {
                    Board = LeaderboardBoard.Production,
                    Category = "Vehicles",
                    Caller = null,
                },
                withCaller: true
            ),
            Does.StartWith(
                """
                The Vehicles production leaderboard of war 142: 14 members have points.
                **1** <@400000000000000001> 12 crates (40 all time)
                """.ReplaceLineEndings("\n")
            )
        );

    [Test]
    public void Request_board_counts_crates() =>
        Assert.That(
            LeaderboardReplies.Text(
                War with
                {
                    Board = LeaderboardBoard.Requests,
                    Caller = null,
                },
                withCaller: true
            ),
            Does.StartWith(
                """
                The MPF order leaderboard of war 142: 14 members have points.
                **1** <@400000000000000001> 12 crates (40 all time)
                """.ReplaceLineEndings("\n")
            )
        );

    [Test]
    public void Empty_board_says_so() =>
        Assert.That(
            LeaderboardReplies.Text(
                new Standings(LeaderboardPeriod.Week, 142, [], null, 0),
                withCaller: true
            ),
            Is.EqualTo("The leaderboard of the last 7 days of war 142: no member has points.")
        );
}
