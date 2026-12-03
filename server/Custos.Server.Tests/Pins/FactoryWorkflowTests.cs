using Custos.Server.Pins.Factories;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The production queues of the factories (issue #218).</summary>
public sealed class FactoryWorkflowTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    /// <summary>The samples of issue #218, which the Maintainer confirmed.</summary>
    [TestCase("Factory", new byte[] { 0, 0, 0, 1, 0, 0, 0 }, "factory.1", "Utility", 6)]
    [TestCase(
        "MassProduction",
        new byte[] { 2, 1, 1, 1, 0, 1, 1 },
        "mass_production.1",
        "Small Arms",
        25
    )]
    public void Version_gives_the_category_of_each_value(
        string codeName,
        byte[] values,
        string id,
        string busiest,
        int queueSize
    )
    {
        var content = new FactoryWorkflow(null!, null!).Read(Parse(Pin(T1, values, codeName)))!;
        var version = FactoryVersions.Select(codeName, content.Orders.Count, 142)!;
        var top = content.Orders.Select((o, i) => (o, i)).MaxBy(p => p.o).i;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(content.Orders, Is.EqualTo(values.Select(v => (short)v)));
            Assert.That(version.Id, Is.EqualTo(id));
            Assert.That(FactoryVersion.CategoryName(version, top), Is.EqualTo(busiest));
            Assert.That(version.QueueSize, Is.EqualTo(queueSize));
        }
    }

    [Test]
    public void Read_gives_nothing_without_values()
    {
        var item = Parse(new Pinned("OriginHex", 0.25f, 0.75f, "Factory", T1, []));

        Assert.That(new FactoryWorkflow(null!, null!).Read(item), Is.Null);
    }

    [Test]
    public async Task Upload_keeps_the_queues_and_each_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Pin(T1, [0, 0, 0, 1, 0, 0, 0]));
        await UploadAsync(factory, Pin(T2, [0, 0, 0, 1, 0, 0, 0]));
        await UploadAsync(factory, Pin(T3, [0, 0, 0, 0, 0, 0, 0]));

        await using var db = factory.CreateDb();
        var queues = await db.FactoryQueues.SingleAsync();
        var changes = await db.FactoryQueuesChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(queues.Version, Is.EqualTo("factory.1"));
            Assert.That(queues.Orders, Is.All.Zero);
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_orders_and_the_free_places_of_each_queue()
    {
        using var factory = Factory();
        await UploadAsync(factory, Pin(T1, [2, 1, 1, 1, 0, 1, 1], "MassProduction"));

        var (section, legend) = await FindSectionAsync(factory, "factory");

        var categories = section.GetProperty("categories").EnumerateArray().ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                section.GetProperty("version").GetString(),
                Is.EqualTo("mass_production.1")
            );
            Assert.That(section.GetProperty("orders").GetInt32(), Is.EqualTo(7));
            Assert.That(categories, Has.Count.EqualTo(7));
            Assert.That(categories[0].GetProperty("name").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(categories[0].GetProperty("orders").GetInt32(), Is.EqualTo(2));
            Assert.That(categories[0].GetProperty("free").GetInt32(), Is.EqualTo(23));
            Assert.That(categories[6].GetProperty("name").GetString(), Is.EqualTo("Structures"));
            Assert.That(legend, Does.StartWith("orders is the count of orders in the queues"));
        }
    }

    [Test]
    public async Task Find_structures_without_a_version_names_the_categories_by_position()
    {
        using var factory = Factory();
        await UploadAsync(factory, Pin(T1, [1, 2, 3]));

        var (section, _) = await FindSectionAsync(factory, "factory");

        var first = section.GetProperty("categories")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(section.TryGetProperty("version", out _), Is.False);
            Assert.That(first.GetProperty("name").GetString(), Is.EqualTo("category 1"));
            Assert.That(first.TryGetProperty("free", out _), Is.False);
        }
    }

    private static Pinned Pin(DateTimeOffset seen, byte[] values, string codeName = "Factory") =>
        new("OriginHex", 0.25f, 0.75f, codeName, seen, [], Values: values);
}
