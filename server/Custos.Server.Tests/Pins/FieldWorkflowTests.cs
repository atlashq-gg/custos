using System.Text.Json;
using Custos.Server.Events;
using Custos.Server.Pins.Fields;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The resource fields (issue #216). The events need Docker for the broker.</summary>
public sealed class FieldWorkflowTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);
    private static readonly DateTimeOffset T4 = T3.AddHours(1);

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    /// <summary>The sample of issue #216.</summary>
    [TestCase("SalvageField", 174, "Metal", 7465)]
    [TestCase("SulfurField", 156, null, 0)]
    [TestCase("CoalField", 153, null, 0)]
    [TestCase("ComponentsField", 86, null, 0)]
    [TestCase("OilField", 0, "Oil", 150)]
    public void Read_gives_the_nodes_and_the_total_in_the_harvesters(
        string codeName,
        short nodes,
        string? item,
        short stored
    )
    {
        var content = new FieldWorkflow(null!).Read(
            Parse(Field(T1, nodes, codeName, item is null ? [] : [("Items", item, stored)]))
        );

        Assert.That(content, Is.EqualTo(new FieldContent(nodes, stored)));
    }

    [Test]
    public void Read_gives_nothing_without_detail_values()
    {
        var item = Parse(new Pinned("OriginHex", 0.25f, 0.75f, "SalvageField", T1, []));

        Assert.That(new FieldWorkflow(null!).Read(item), Is.Null);
    }

    [Test]
    public async Task Upload_keeps_the_field_and_each_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Field(T1, 174, stored: 7465));
        await UploadAsync(factory, Field(T2, 174, stored: 7465));
        await UploadAsync(factory, Field(T3, 0, stored: 7500));
        // An older sighting that arrives late is stale.
        await UploadAsync(factory, Field(T2.AddMinutes(1), 150, stored: 7400));

        await using var db = factory.CreateDb();
        var field = await db.Fields.SingleAsync();
        var changes = await db.FieldChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.Nodes, Is.Zero);
            Assert.That(field.Stored, Is.EqualTo(7500));
            Assert.That(field.DepletedAt, Is.EqualTo(T3));
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_depletion_until_a_respawn()
    {
        using var factory = Factory();
        await UploadAsync(factory, Field(T1, 100));
        await UploadAsync(factory, Field(T2, 0));
        await UploadAsync(factory, Field(T3, 0, stored: 10));

        var (field, legend) = await FindSectionAsync(factory, "field");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.GetProperty("depleted_at").GetDateTimeOffset(), Is.EqualTo(T2));
            Assert.That(field.EnumerateObject().Count(), Is.EqualTo(1));
            Assert.That(legend, Does.StartWith("depleted_at is the first sighting at 0 nodes"));
        }

        await UploadAsync(factory, Field(T4, 200, stored: 10));

        await AssertNoSectionAsync(factory);
    }

    /// <summary>The first sighting at 0 nodes is not a depletion, and an oil field has no
    /// nodes.</summary>
    [TestCase("SalvageField")]
    [TestCase(FieldWorkflow.OilField)]
    public async Task Find_structures_shows_no_section_without_a_depletion(string codeName)
    {
        using var factory = Factory();
        await UploadAsync(factory, Field(T1, 0, codeName));
        await UploadAsync(factory, Field(T2, 0, codeName));

        await AssertNoSectionAsync(factory);
    }

    [Test]
    public async Task Depletion_and_spawn_give_events_but_the_first_sighting_does_not()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        // No harvester stock, so the stockpile workflow publishes nothing.
        await UploadAsync(factory, Field(T1, 0));
        await UploadAsync(factory, Field(T2, 0));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);

        await UploadAsync(factory, Field(T3, 174));

        var spawned = await reader.NextAsync();
        var data = spawned.Body.GetProperty("data");
        var message = data.GetProperty("message");
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(spawned.Body);
            Assert.That(
                spawned.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Guild}", FieldWorkflow.SpawnedType))
            );
            Assert.That(
                message.GetProperty("text").GetString(),
                Does.EndWith(": field spawned (174 nodes)")
            );
            Assert.That(message.GetProperty("reference").GetString(), Does.StartWith("field:"));
            Assert.That(
                message.GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
            Assert.That(data.GetProperty("nodes").GetInt32(), Is.EqualTo(174));
            Assert.That(data.GetProperty("previous_nodes").GetInt32(), Is.Zero);
            Assert.That(data.GetProperty("previous_seen_at").GetDateTimeOffset(), Is.EqualTo(T2));
            Assert.That(data.GetProperty("observed_at").GetDateTimeOffset(), Is.EqualTo(T3));
            Assert.That(data.GetProperty("war").GetInt32(), Is.EqualTo(142));
        }

        await UploadAsync(factory, Field(T4, 0));

        var depleted = await reader.NextAsync();
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(depleted.Body);
            Assert.That(
                depleted.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Guild}", FieldWorkflow.DepletedType))
            );
            Assert.That(
                depleted
                    .Body.GetProperty("data")
                    .GetProperty("message")
                    .GetProperty("text")
                    .GetString(),
                Does.EndWith(": field depleted")
            );
        }
    }

    /// <summary>The sample of issue #216 has 7465 Metal at a salvage field.</summary>
    [TestCase("OilField", "Oil", 100, 150)]
    [TestCase("SalvageField", "Metal", 7465, 7500)]
    public async Task Harvesters_that_reach_the_capacity_give_an_event(
        string codeName,
        string item,
        short before,
        short capacity
    )
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Field(T1, 0, codeName, [("Items", item, before)]));
        await UploadAsync(factory, Field(T2, 0, codeName, [("Items", item, capacity)]));

        // The stockpile workflow also publishes the change of the oil in the harvesters.
        var full = await NextAsync(reader, FieldWorkflow.FullType);
        var data = full.GetProperty("data");
        var message = data.GetProperty("message");
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(full);
            Assert.That(
                message.GetProperty("text").GetString(),
                Does.EndWith($": storage full ({capacity})")
            );
            Assert.That(
                message.GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
            Assert.That(FieldWorkflow.Capacity(codeName), Is.EqualTo(capacity));
            Assert.That(data.GetProperty("stored").GetInt32(), Is.EqualTo(capacity));
            Assert.That(data.GetProperty("previous_stored").GetInt32(), Is.EqualTo(before));
            Assert.That(data.GetProperty("previous_seen_at").GetDateTimeOffset(), Is.EqualTo(T1));
        }

        // Full harvesters stop, so an unchanged state gives an event again.
        await UploadAsync(factory, Field(T3, 0, codeName, [("Items", item, capacity)]));
        await NextAsync(reader, FieldWorkflow.FullType);
    }

    [Test]
    public async Task First_sighting_of_full_harvesters_gives_an_event()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Field(T1, 0, FieldWorkflow.OilField, [("Items", "Oil", 150)]));

        var data = (await NextAsync(reader, FieldWorkflow.FullType)).GetProperty("data");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(data.GetProperty("stored").GetInt32(), Is.EqualTo(150));
            Assert.That(data.TryGetProperty("previous_stored", out _), Is.False);
            Assert.That(data.TryGetProperty("previous_seen_at", out _), Is.False);
        }
    }

    private static Pinned Field(
        DateTimeOffset seen,
        short nodes,
        string codeName = "SalvageField",
        (string, string, short)[]? entries = null
    ) => new("OriginHex", 0.25f, 0.75f, codeName, seen, entries ?? [], DetailValues: (nodes, 0));

    private static Pinned Field(DateTimeOffset seen, short nodes, short stored) =>
        Field(seen, nodes, entries: stored == 0 ? [] : [("Items", "Metal", stored)]);

    /// <summary>The body of the next event of the type. Other events come before it.</summary>
    private static async Task<JsonElement> NextAsync(Broker.StreamReader reader, string type)
    {
        for (var i = 0; i < 10; i++)
        {
            var received = await reader.NextAsync();
            if (received.Subject == EventPublisher.Subject($"{Guild}", type))
                return received.Body;
        }

        throw new AssertionException($"No event of the type {type}.");
    }

    private static async Task AssertNoSectionAsync(CustosFactory factory)
    {
        var root = await FindStructuresAsync(factory);

        var item = root.GetProperty("items")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                item.TryGetProperty("details", out var details)
                    && details.TryGetProperty("field", out _),
                Is.False
            );
            Assert.That(root.TryGetProperty("details_legend", out _), Is.False);
        }
    }
}
