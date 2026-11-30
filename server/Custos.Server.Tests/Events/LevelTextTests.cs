using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.Storage;

namespace Custos.Server.Tests.Events;

public sealed class LevelTextTests
{
    private static readonly GameCatalog Catalog = GameCatalog.Load(
        Path.Combine(AppContext.BaseDirectory, "TestData", "test-catalog.json")
    );

    private static readonly TargetEntry Rifles = new("RifleC", true, Minimum: 40);
    private static readonly TargetEntry Trucks = new("TruckC", false, Minimum: 5, Priority: 1);

    [Test]
    public void Entry_below_the_minimum_gives_a_low_event_with_all_low_entries_new_first()
    {
        var level = Make(
            [("item_crate", "RifleC", 50), ("vehicle", "TruckC", 2)],
            [("item_crate", "RifleC", 30), ("vehicle", "TruckC", 2)],
            Rifles,
            Trucks
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(level?.Type, Is.EqualTo(LevelText.LowType));
            Assert.That(
                level?.Text.Split('\n'),
                Is.EqualTo(
                    new[]
                    {
                        "Depot, Main: below the minimum",
                        "Test Rifle crates (30/40, low!)",
                        "Test Truck (2/5, low!)",
                    }
                )
            );
            Assert.That(
                level?.Low.Select(l => l.CodeName),
                Is.EqualTo(new[] { "RifleC", "TruckC" })
            );
            Assert.That(level?.Restocked, Is.Empty);
        }
    }

    [Test]
    public void Entry_that_stays_below_the_minimum_gives_nothing() =>
        Assert.That(
            Make([("item_crate", "RifleC", 30)], [("item_crate", "RifleC", 20)], Rifles),
            Is.Null
        );

    [Test]
    public void Entry_that_goes_away_has_the_total_0() =>
        Assert.That(
            Make([("item_crate", "RifleC", 50)], [("vehicle", "TruckC", 9)], Rifles)?.Text,
            Is.EqualTo("Depot, Main: below the minimum\nTest Rifle crates (0/40, low!)")
        );

    [Test]
    public void Entry_back_at_the_minimum_gives_a_restocked_event_with_the_entries_still_low()
    {
        var level = Make(
            [("item_crate", "RifleC", 30), ("vehicle", "TruckC", 2)],
            [("item_crate", "RifleC", 40), ("vehicle", "TruckC", 1)],
            Rifles,
            Trucks
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(level?.Type, Is.EqualTo(LevelText.RestockedType));
            Assert.That(
                level?.Text,
                Is.EqualTo(
                    "Depot, Main: restocked\nTest Rifle crates (40/40)\nTest Truck (1/5, low!)"
                )
            );
            Assert.That(level?.Restocked.Single().CodeName, Is.EqualTo("RifleC"));
            Assert.That(level?.Low.Single().CodeName, Is.EqualTo("TruckC"));
        }
    }

    [Test]
    public void New_low_entry_comes_before_a_restocked_entry() =>
        Assert.That(
            Make(
                [("item_crate", "RifleC", 30), ("vehicle", "TruckC", 9)],
                [("item_crate", "RifleC", 40), ("vehicle", "TruckC", 1)],
                Rifles,
                Trucks
            )?.Type,
            Is.EqualTo(LevelText.LowType)
        );

    [Test]
    public void Target_counts_only_the_entries_of_its_form() =>
        Assert.That(
            Make([("item_crate", "RifleC", 50)], [("item", "RifleC", 100)], Rifles)?.Text,
            Is.EqualTo("Depot, Main: below the minimum\nTest Rifle crates (0/40, low!)")
        );

    [Test]
    public void New_stockpile_and_target_without_a_minimum_give_nothing()
    {
        Dictionary<EntryKey, int> after = new() { [new("item_crate", "RifleC")] = 1 };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                LevelText.Make("Depot", "Main", null, after, [Rifles], Catalog, 5, 500),
                Is.Null
            );
            Assert.That(
                Make(
                    [("item_crate", "RifleC", 50)],
                    [("item_crate", "RifleC", 1)],
                    new TargetEntry("RifleC", true, Priority: 1)
                ),
                Is.Null
            );
        }
    }

    [Test]
    public void Text_keeps_the_limits()
    {
        TargetEntry[] targets =
        [
            .. Enumerable.Range(1, 4).Select(i => new TargetEntry($"I{i}", true, Minimum: 10)),
        ];
        var before = Enumerable.Range(1, 4).Select(i => ("item_crate", $"I{i}", 10)).ToArray();

        Assert.That(
            LevelText
                .Make("Depot", "Main", Entries(before), Entries([]), targets, Catalog, 2, 100)
                ?.Text,
            Is.EqualTo(
                "Depot, Main: below the minimum\nI1 crates (0/10, low!)\nI2 crates (0/10, low!)"
                    + "\n+2 more"
            )
        );
    }

    private static LevelChange? Make(
        (string Category, string CodeName, int Quantity)[] before,
        (string Category, string CodeName, int Quantity)[] after,
        params TargetEntry[] targets
    ) =>
        LevelText.Make(
            "Depot",
            "Main",
            Entries(before),
            Entries(after),
            targets,
            Catalog,
            5,
            EventText.SpecMaxLength
        );

    private static Dictionary<EntryKey, int> Entries(
        (string Category, string CodeName, int Quantity)[] entries
    ) => entries.ToDictionary(e => new EntryKey(e.Category, e.CodeName), e => e.Quantity);
}
