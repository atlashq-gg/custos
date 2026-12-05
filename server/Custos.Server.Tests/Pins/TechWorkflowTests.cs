using Custos.Server.Events;
using Custos.Server.Pins.Tech;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The tech of the structures. The events need Docker for the broker.</summary>
public sealed class TechWorkflowTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    /// <summary>All items unlocked but the Advanced Bunker.</summary>
    private static readonly byte[] Built = [.. Enumerable.Repeat((byte)100, 10), 0];

    private static readonly byte[] Advanced = [.. Enumerable.Repeat((byte)100, 11)];

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    [Test]
    public void Read_gives_the_progress_of_each_item()
    {
        var item = Parse(Base(T1, Built));

        Assert.That(
            new TechWorkflow(null!, null!).Read(item)!.Progress,
            Is.EqualTo(Built.Select(b => (short)b))
        );
    }

    [Test]
    public void Read_gives_nothing_without_values()
    {
        var item = Parse(Base(T1, []));

        Assert.That(new TechWorkflow(null!, null!).Read(item), Is.Null);
    }

    [Test]
    public void Version_is_the_newest_one_of_the_war_with_the_same_count()
    {
        HashSet<string> codeNames = ["FortBaseT2"];
        TechVersion first = new("fort_base.1", codeNames, 0, ["A", "B"]);
        TechVersion second = new("fort_base.2", codeNames, 150, ["C", "D"]);
        TechVersion[] versions = [first, second];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(TechVersions.Select(versions, "FortBaseT2", 2, 142), Is.EqualTo(first));
            Assert.That(TechVersions.Select(versions, "FortBaseT2", 2, 150), Is.EqualTo(second));
            Assert.That(TechVersions.Select(versions, "FortBaseT2", 3, 150), Is.Null);
            Assert.That(TechVersions.Select(versions, "FortBaseT1", 2, 150), Is.Null);
            // A row of the first version keeps its names after the second version exists.
            Assert.That(TechVersion.ItemName(first, 0), Is.EqualTo("A"));
            Assert.That(TechVersion.ItemName(null, 0), Is.EqualTo("tech 1"));
        }
    }

    [Test]
    public void Bunker_bases_have_eleven_items()
    {
        Assert.That(
            TechVersions.Select("FortBaseT3", 11, 142)?.Items[10],
            Is.EqualTo("Advanced Bunker")
        );
    }

    [Test]
    public async Task Upload_keeps_the_progress_and_a_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Base(T1, Built));
        await UploadAsync(factory, Base(T2, Built));
        await UploadAsync(factory, Base(T3, Advanced));

        await using var db = factory.CreateDb();
        var tech = await db.StructureTech.SingleAsync();
        var changes = await db.StructureTechChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tech.Version, Is.EqualTo("fort_base.1"));
            Assert.That(tech.Progress, Is.EqualTo(Advanced.Select(b => (short)b)));
            Assert.That(tech.ObservedAt, Is.EqualTo(T3));
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_items_with_their_names_but_not_the_locked_ones()
    {
        using var factory = Factory();
        await UploadAsync(factory, Base(T1, [.. Built[..9], 40, 0]));

        var (tech, legend) = await FindSectionAsync(factory, "tech");

        var items = tech.GetProperty("items").EnumerateArray().ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tech.GetProperty("version").GetString(), Is.EqualTo("fort_base.1"));
            Assert.That(items, Has.Count.EqualTo(10));
            Assert.That(items[9].GetProperty("name").GetString(), Is.EqualTo("Deployment Point"));
            Assert.That(items[9].GetProperty("progress").GetInt32(), Is.EqualTo(40));
            Assert.That(legend, Does.StartWith("progress is in percent"));
            Assert.That(legend, Does.Contain("An item that is not in items is locked (0 %)."));
        }
    }

    [TestCase("ForwardBase1", "forward_base.1", 3, "Large Garrison")]
    [TestCase("RelicBase2", "relic_base.1", 4, "Fortifications")]
    [TestCase("TownBase3", "town_base.1", 6, "Fortifications")]
    [TestCase("GarrisonStation", "garrison_station.1", 5, "Artillery Shelter")]
    public async Task Other_structures_have_the_items_of_their_tech_tree(
        string codeName,
        string version,
        int count,
        string last
    )
    {
        using var factory = Factory();
        await UploadAsync(factory, Base(T1, [.. Enumerable.Repeat((byte)100, count)], codeName));

        var items = (await FindSectionAsync(factory, "tech")).Section;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(items.GetProperty("version").GetString(), Is.EqualTo(version));
            Assert.That(items.GetProperty("items").GetArrayLength(), Is.EqualTo(count));
            Assert.That(
                items.GetProperty("items")[count - 1].GetProperty("name").GetString(),
                Is.EqualTo(last)
            );
        }
    }

    [Test]
    public async Task Values_of_an_unknown_version_keep_their_index()
    {
        using var factory = Factory();
        await UploadAsync(factory, Base(T1, [100, 50]));

        await using var db = factory.CreateDb();
        var tech = await db.StructureTech.SingleAsync();
        var items = (await FindSectionAsync(factory, "tech")).Section.GetProperty("items");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tech.Version, Is.Null);
            Assert.That(items[1].GetProperty("name").GetString(), Is.EqualTo("tech 2"));
            Assert.That(items[1].GetProperty("progress").GetInt32(), Is.EqualTo(50));
        }
    }

    [Test]
    public async Task Unlocked_item_gives_an_event_but_the_first_sighting_and_a_drop_do_not()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Base(T1, Built));
        // Progress below 100 gives no event.
        await UploadAsync(factory, Base(T2, [.. Built[..10], 60]));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);

        await UploadAsync(factory, Base(T3, Advanced));

        var received = await reader.NextAsync();
        var data = received.Body.GetProperty("data");
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(received.Body);
            Assert.That(
                received.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Guild}", TechWorkflow.Type))
            );
            Assert.That(
                data.GetProperty("unlocked").EnumerateArray().Select(u => u.GetString()),
                Is.EqualTo(new[] { "Advanced Bunker" })
            );
            Assert.That(data.GetProperty("version").GetString(), Is.EqualTo("fort_base.1"));
            Assert.That(data.GetProperty("war").GetInt32(), Is.EqualTo(142));
            Assert.That(
                data.GetProperty("message").GetProperty("text").GetString(),
                Does.EndWith(": tech unlocked: Advanced Bunker")
            );
            Assert.That(
                data.GetProperty("message").GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
        }

        await UploadAsync(factory, Base(T3.AddHours(1), Built));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);
    }

    [Test]
    public async Task Item_that_goes_from_0_to_100_between_two_sightings_gives_an_event()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Base(T1, Built));
        await UploadAsync(factory, Base(T2, Advanced));

        var data = (await NextAsync(reader, TechWorkflow.Type)).GetProperty("data");

        Assert.That(
            data.GetProperty("unlocked").EnumerateArray().Select(u => u.GetString()),
            Is.EqualTo(new[] { "Advanced Bunker" })
        );
    }

    private static Pinned Base(
        DateTimeOffset seen,
        byte[] values,
        string codeName = "FortBaseT2"
    ) => new("OriginHex", 0.25f, 0.75f, codeName, seen, [], Values: values);
}
