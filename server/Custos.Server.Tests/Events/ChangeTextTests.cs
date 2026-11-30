using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.Storage;

namespace Custos.Server.Tests.Events;

public sealed class ChangeTextTests
{
    private const int MaxChanges = 5;
    private const int MaxLength = ChangeText.SpecMaxLength;

    private static readonly GameCatalog Catalog = GameCatalog.Load(
        Path.Combine(AppContext.BaseDirectory, "TestData", "test-catalog.json")
    );

    [Test]
    public void New_stockpile_gives_the_number_of_items() =>
        Assert.That(
            Make(null, ("item", "RifleC", 5), ("vehicle", "TruckC", 1)),
            Is.EqualTo("Depot, Main: new, 2 items")
        );

    [Test]
    public void Change_gives_the_place_and_each_change_with_before_and_after() =>
        Assert.That(
            Make(
                [("item_crate", "RifleC", 20), ("item", "RifleC", 3), ("vehicle", "TruckC", 2)],
                ("item_crate", "RifleC", 40),
                ("vehicle", "TruckC", 2)
            ),
            Is.EqualTo("Depot, Main\nTest Rifle -3 (0)\nTest Rifle crates +20 (40)")
        );

    [Test]
    public void Entry_that_goes_to_0_comes_before_a_larger_change() =>
        Assert.That(
            Lines(
                Make(
                    [("item_crate", "RifleC", 1), ("vehicle", "TruckC", 1)],
                    ("item_crate", "RifleC", 100)
                )
            ),
            Is.EqualTo(new[] { "Depot, Main", "Test Truck -1 (0)", "Test Rifle crates +99 (100)" })
        );

    [Test]
    public void Loose_entry_counts_in_crates_of_its_crate_size() =>
        // 60 loose rifles are 3 crates of 20. 5 rifle crates are more.
        Assert.That(
            Lines(
                Make(
                    [("item", "RifleC", 100), ("item_crate", "RifleC", 10)],
                    ("item", "RifleC", 160),
                    ("item_crate", "RifleC", 15)
                )
            ),
            Is.EqualTo(new[] { "Depot, Main", "Test Rifle crates +5 (15)", "Test Rifle +60 (160)" })
        );

    [Test]
    public void Decrease_comes_before_an_increase_of_the_same_size() =>
        Assert.That(
            Lines(
                Make(
                    [("item_crate", "A", 10), ("item_crate", "B", 10)],
                    ("item_crate", "A", 15),
                    ("item_crate", "B", 5)
                )
            ),
            Is.EqualTo(new[] { "Depot, Main", "B crates -5 (5)", "A crates +5 (15)" })
        );

    [Test]
    public void Priority_entry_comes_before_a_larger_change() =>
        Assert.That(
            Lines(
                Make(
                    "Depot",
                    Entries([
                        ("item_crate", "A", 10),
                        ("item_crate", "B", 10),
                        ("item_crate", "C", 10),
                    ]),
                    Entries([
                        ("item_crate", "A", 0),
                        ("item_crate", "B", 11),
                        ("item_crate", "C", 12),
                    ]),
                    new TargetEntry("C", true, Priority: 2),
                    new TargetEntry("B", true, Priority: 1)
                )
            ),
            Is.EqualTo(
                new[] { "Depot, Main", "B crates +1 (11)", "C crates +2 (12)", "A crates -10 (0)" }
            )
        );

    [Test]
    public void Change_below_the_minimum_comes_first_and_its_line_says_so() =>
        Assert.That(
            Lines(
                Make(
                    "Depot",
                    Entries([("item_crate", "RifleC", 50), ("vehicle", "TruckC", 9)]),
                    Entries([("item_crate", "RifleC", 30), ("vehicle", "TruckC", 1)]),
                    new TargetEntry("TruckC", false, Priority: 1),
                    new TargetEntry("riflec", true, Minimum: 40)
                )
            ),
            Is.EqualTo(
                new[] { "Depot, Main", "Test Rifle crates -20 (30/40, low!)", "Test Truck -8 (1)" }
            )
        );

    [Test]
    public void Total_at_the_minimum_gives_the_minimum_without_low() =>
        Assert.That(
            Lines(
                Make(
                    "Depot",
                    Entries([("item_crate", "RifleC", 30)]),
                    Entries([("item_crate", "RifleC", 40)]),
                    new TargetEntry("RifleC", true, Minimum: 40)
                )
            ),
            Is.EqualTo(new[] { "Depot, Main", "Test Rifle crates +10 (40/40)" })
        );

    [Test]
    public void Target_of_the_other_form_does_not_apply() =>
        // The target is for loose rifles. The change is of rifle crates.
        Assert.That(
            Lines(
                Make(
                    "Depot",
                    Entries([("item_crate", "RifleC", 50)]),
                    Entries([("item_crate", "RifleC", 30)]),
                    new TargetEntry("RifleC", false, Minimum: 40)
                )
            ),
            Is.EqualTo(new[] { "Depot, Main", "Test Rifle crates -20 (30)" })
        );

    [Test]
    public void More_than_5_changes_give_the_number_of_the_others()
    {
        var before = Enumerable.Range(1, 8).Select(i => ("item_crate", $"I{i}", i)).ToArray();
        var after = Enumerable.Range(1, 8).Select(i => ("item_crate", $"I{i}", i * 2)).ToArray();

        Assert.That(
            Lines(Make(before, after)),
            Is.EqualTo(
                new[]
                {
                    "Depot, Main",
                    "I8 crates +8 (16)",
                    "I7 crates +7 (14)",
                    "I6 crates +6 (12)",
                    "I5 crates +5 (10)",
                    "I4 crates +4 (8)",
                    "+3 more",
                }
            )
        );
    }

    [Test]
    public void Long_text_has_fewer_change_lines_and_stays_in_the_limit()
    {
        var label = new string('x', 400);
        var before = Enumerable.Range(1, 8).Select(i => ("item_crate", $"{label}{i}", 1)).ToArray();

        var text = Make("Depot", Entries(before), Entries([]));

        Assert.That(text, Has.Length.LessThanOrEqualTo(MaxLength));
        Assert.That(text, Does.EndWith("\n+7 more"));
    }

    [Test]
    public void Long_label_is_cut_at_the_limit_of_a_message() =>
        Assert.That(Make(new string('x', 600), null, Entries([])), Has.Length.EqualTo(MaxLength));

    [Test]
    public void Text_keeps_the_limits_of_the_configuration()
    {
        var before = Enumerable.Range(1, 4).Select(i => ("item_crate", $"I{i}", i)).ToArray();
        var after = Enumerable.Range(1, 4).Select(i => ("item_crate", $"I{i}", i * 2)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(
                ChangeText.Make(
                    "Depot",
                    "Main",
                    Entries(before),
                    Entries(after),
                    [],
                    Catalog,
                    2,
                    100
                ),
                Is.EqualTo("Depot, Main\nI4 crates +4 (8)\nI3 crates +3 (6)\n+2 more")
            );
            Assert.That(
                ChangeText.Make("Depot", "Main", null, Entries(after), [], Catalog, 2, 10),
                Is.EqualTo("Depot, Ma…")
            );
        });
    }

    [Test]
    public void Change_of_an_entry_with_the_quantity_0_gives_no_text() =>
        Assert.That(Make([("item", "RifleC", 0)]), Is.Null);

    private static string? Make(
        (string Category, string CodeName, int Quantity)[]? before,
        params (string Category, string CodeName, int Quantity)[] after
    ) => Make("Depot", before is null ? null : Entries(before), Entries(after));

    private static string? Make(
        string label,
        Dictionary<EntryKey, int>? before,
        Dictionary<EntryKey, int> after,
        params TargetEntry[] targets
    ) => ChangeText.Make(label, "Main", before, after, targets, Catalog, MaxChanges, MaxLength);

    private static string[] Lines(string? text) => text?.Split('\n') ?? [];

    private static Dictionary<EntryKey, int> Entries(
        (string Category, string CodeName, int Quantity)[] entries
    ) => entries.ToDictionary(e => new EntryKey(e.Category, e.CodeName), e => e.Quantity);
}
