using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;

namespace Custos.Server.Tests.Discord;

public sealed class TargetRepliesTests
{
    private static readonly TargetReplies Replies = new(
        null!,
        null!,
        null!,
        GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, "TestData", "test-catalog.json")),
        null!
    );

    [Test]
    public void Entry_line_gives_the_name_and_the_values() =>
        Assert.That(
            new[]
            {
                Replies.Line(new TargetEntry("RifleC", true, 40, 1)),
                Replies.Line(new TargetEntry("TruckC", false, Priority: 2)),
            },
            Is.EqualTo(
                new[] { "- Test Rifle crates: minimum 40, priority 1", "- Test Truck: priority 2" }
            )
        );

    [Test]
    public void Change_line_gives_the_time_and_the_user_as_mentions() =>
        Assert.That(
            TargetReplies.Change(
                DateTimeOffset.FromUnixTimeSeconds(1_800_000_000),
                400000000000000001,
                "apply Seaport",
                "merge",
                1
            ),
            Is.EqualTo("- <t:1800000000:f> <@400000000000000001>: apply Seaport (merge), 1 entry")
        );

    [Test]
    public void Lines_stop_at_the_limit_of_a_message()
    {
        var text = TargetReplies.Lines("Title", Enumerable.Repeat(new string('x', 99), 40));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Has.Length.LessThanOrEqualTo(1802));
            Assert.That(text, Does.StartWith("Title\n").And.EndWith("\n…"));
        }
    }
}
