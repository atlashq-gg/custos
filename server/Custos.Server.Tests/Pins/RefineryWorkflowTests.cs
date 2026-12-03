using Custos.Server.Events;
using Custos.Server.Pins.Refineries;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The queues and the outputs of the refineries (issue #217). The events need Docker for
/// the broker.</summary>
public sealed class RefineryWorkflowTests
{
    private const int Squad = 573;
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    /// <summary>The sample of issue #217: the squad queue of a player, and two empty personal
    /// outputs.</summary>
    private static readonly PinnedRefinery Sample = new(
        Squad,
        [(3, 0, 66, 0), (0, 210, 147, 49), (1, 0, 10, 0), (2, 795, 41, 1485)],
        [(null, 0, 0), (null, 2, 0)]
    );

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    [Test]
    public void Read_gives_the_queue_and_the_outputs_with_their_access()
    {
        var content = Workflow().Read(Parse(Refinery(T1, Sample)))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(content.SquadId, Is.EqualTo(Squad));
            Assert.That(content.Slots, Has.Count.EqualTo(6));
            Assert.That(
                content.Slots[1],
                Is.EqualTo(new RefinerySlot("order", 0, Squad, 210, 147, 49))
            );
            Assert.That(
                content.Slots[4],
                Is.EqualTo(new RefinerySlot("storage", 0, null, null, 0, null))
            );
        }
    }

    [Test]
    public void Read_gives_nothing_without_an_access_level()
    {
        var item = Parse(new Pinned("OriginHex", 0.25f, 0.75f, "Refinery", T1, []));

        Assert.That(Workflow().Read(item), Is.Null);
    }

    /// <summary>A squad output holds as much as a personal output (the Maintainer).</summary>
    [TestCase(0, 12500, 25000)]
    [TestCase(1, 6000, 60000)]
    [TestCase(2, 12000, 60000)]
    [TestCase(9, 1000, 1000)]
    public void Recipe_gives_the_output_limit_and_the_input_limit_of_a_player(
        int recipe,
        int limit,
        int sourceLimit
    )
    {
        var version = RefineryVersions.Select("Refinery", 142);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(RefineryWorkflow.OutputLimit(version, recipe), Is.EqualTo(limit));
            Assert.That(version!.Recipe(recipe)!.SourceLimit, Is.EqualTo(sourceLimit));
            Assert.That(RefineryWorkflow.OutputLimit(version, 10), Is.Null);
        }
    }

    [Test]
    public void Estimate_runs_the_inputs_in_parallel()
    {
        var estimate = RefineryEstimates.Estimate(
            [new(1000, 1000, T1), new(500, 250, T1)],
            0,
            T1,
            2,
            12500,
            T1.AddSeconds(500)
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(estimate.Left, Is.EqualTo(new[] { 500, 0 }));
            Assert.That(estimate.Pending, Is.EqualTo(500));
            Assert.That(estimate.Refined, Is.EqualTo(500));
        }
    }

    [Test]
    public void Estimate_stops_the_inputs_at_a_full_output()
    {
        // 1500 source could run, but the output has room for 1000 source (500 refined).
        var estimate = RefineryEstimates.Estimate(
            [new(1000, 1000, T1), new(500, 250, T1)],
            12000,
            T1,
            2,
            12500,
            T1.AddSeconds(1000)
        );
        var full = RefineryEstimates.Estimate([new(1000, 1000, T1)], 12500, T1, 2, 12500, T2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(estimate.Left, Is.EqualTo(new[] { 334, 167 }));
            Assert.That(estimate.Refined, Is.EqualTo(12500));
            Assert.That(full.Left, Is.EqualTo(new[] { 1000 }));
            Assert.That(full.Refined, Is.EqualTo(12500));
        }
    }

    [Test]
    public void Estimate_runs_an_older_input_until_the_last_upload_of_the_queue()
    {
        var estimate = RefineryEstimates.Estimate(
            [new(1000, 1000, T1.AddSeconds(-500))],
            100,
            T1,
            2,
            12500,
            T1
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(estimate.Left, Is.EqualTo(new[] { 500 }));
            // The output of the last upload already holds the source that ran before it.
            Assert.That(estimate.Refined, Is.EqualTo(100));
        }
    }

    [Test]
    public async Task Upload_keeps_one_queue_of_the_player_and_each_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Refinery(T1, Sample));
        await UploadAsync(factory, Refinery(T2, Sample));
        // The player changes to a personal queue.
        await UploadAsync(factory, Refinery(T3, new PinnedRefinery(null, [(0, 100, 5, 20)], [])));
        // A refinery without a queue of the uploader keeps no row.
        await UploadAsync(factory, Refinery(T3, new PinnedRefinery(null, [], []), x: 0.5f));

        await using var db = factory.CreateDb();
        var queue = await db.RefineryQueues.SingleAsync();
        var changes = await db.RefineryQueueChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(queue.SquadId, Is.Null);
            Assert.That(queue.DiscordUserId, Is.EqualTo(User));
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            Assert.That(changes.Select(c => c.SquadId), Is.EqualTo(new int?[] { Squad, null }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Submission_is_at_least_the_rise_and_the_estimate_counts_the_used_source()
    {
        using var factory = Factory();
        await UploadAsync(factory, Refinery(T1, Salvage(1000, 7200)));
        // Half of the 7200 seconds passed, so 500 of the 1000 are left: 100 are new.
        await UploadAsync(factory, Refinery(T2, Salvage(600, 3600)));
        // All 3600 seconds passed, so all 5600 are new.
        await UploadAsync(factory, Refinery(T3, Salvage(5600, 20000)));

        await using var db = factory.CreateDb();
        var submissions = await db.RefinerySubmissions.OrderBy(s => s.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(submissions.Select(s => s.Submitted), Is.EqualTo(new[] { 1000, 0, 5000 }));
            Assert.That(
                submissions.Select(s => s.Estimated),
                Is.EqualTo(new[] { 1000, 100, 5600 })
            );
            // The first sighting of a queue has no time before it.
            Assert.That(submissions[0].PreviousSeenAt, Is.Null);
            Assert.That(submissions[2].PreviousSeenAt, Is.EqualTo(T2));
            Assert.That(submissions[2].ObservedAt, Is.EqualTo(T3));
            Assert.That(submissions[2].SourceCodeName, Is.EqualTo("Metal"));
            Assert.That(submissions[2].SquadId, Is.EqualTo(Squad));
        }
    }

    [Test]
    public async Task Stopped_queue_uses_no_source()
    {
        using var factory = Factory();
        // The squad output of Diesel is full (6000), so the queue stopped.
        await UploadAsync(factory, Refinery(T1, new(Squad, [(1, 1000, 6000, 1200)], [])));
        await UploadAsync(factory, Refinery(T2, new(Squad, [(1, 1500, 6000, 1800)], [])));
        // The same source and seconds left: a player collected the output, but put nothing in.
        await UploadAsync(factory, Refinery(T3, new(Squad, [(1, 1500, 0, 1800)], [])));

        await using var db = factory.CreateDb();
        var submissions = await db.RefinerySubmissions.OrderBy(s => s.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(submissions.Select(s => s.ObservedAt), Is.EqualTo(new[] { T1, T2 }));
            Assert.That(submissions[1].Submitted, Is.EqualTo(500));
            Assert.That(submissions[1].Estimated, Is.EqualTo(500));
        }
    }

    [Test]
    public async Task Find_structures_shows_my_active_orders_and_the_outputs()
    {
        using var factory = Factory();
        // The estimates use the time of the request, so the upload is one minute old.
        var seen = DateTimeOffset.UtcNow.AddMinutes(-1);
        await UploadAsync(factory, Refinery(seen, Sample));

        var (refinery, legend) = await FindSectionAsync(factory, "refinery");

        var mine = refinery.GetProperty("mine");
        var order = mine.GetProperty("orders").EnumerateArray().Single();
        var outputs = refinery.GetProperty("outputs");
        var squad = outputs[0];
        var salvage = squad.GetProperty("slots")[0];
        var powder = squad.GetProperty("slots")[2];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mine.GetProperty("access").GetString(), Is.EqualTo("squad"));
            Assert.That(mine.GetProperty("squad_id").GetInt32(), Is.EqualTo(Squad));
            // The 49 seconds of Basic Materials passed: only Explosive Powder is active.
            Assert.That(order.GetProperty("recipe").GetInt32(), Is.EqualTo(2));
            Assert.That(order.GetProperty("source_left").GetInt32(), Is.EqualTo(795));
            Assert.That(order.GetProperty("source_left_now").GetInt32(), Is.InRange(1, 794));
            Assert.That(order.GetProperty("source_limit").GetInt32(), Is.EqualTo(60000));
            Assert.That(order.GetProperty("seconds_left").GetInt32(), Is.EqualTo(1485));
            Assert.That(outputs.GetArrayLength(), Is.EqualTo(2));
            Assert.That(squad.GetProperty("access").GetString(), Is.EqualTo("squad"));
            Assert.That(squad.GetProperty("slots").GetArrayLength(), Is.EqualTo(4));
            Assert.That(salvage.GetProperty("refined_code_name").GetString(), Is.EqualTo("Cloth"));
            Assert.That(salvage.GetProperty("pending").GetInt32(), Is.EqualTo(210));
            Assert.That(salvage.GetProperty("pending_now").GetInt32(), Is.Zero);
            Assert.That(salvage.GetProperty("refined").GetInt32(), Is.EqualTo(147));
            // 210 Salvage at 2 for 1 gives 105 Basic Materials.
            Assert.That(salvage.GetProperty("refined_now").GetInt32(), Is.EqualTo(252));
            Assert.That(salvage.GetProperty("output_limit").GetInt32(), Is.EqualTo(12500));
            Assert.That(salvage.GetProperty("full_now").GetBoolean(), Is.False);
            Assert.That(powder.GetProperty("pending").GetInt32(), Is.EqualTo(795));
            Assert.That(powder.GetProperty("refined_now").GetInt32(), Is.GreaterThan(41));
            // The personal output of the caller: its two empty slots.
            Assert.That(outputs[1].GetProperty("access").GetString(), Is.EqualTo("personal"));
            Assert.That(outputs[1].GetProperty("slots").GetArrayLength(), Is.EqualTo(2));
            Assert.That(legend, Does.StartWith("mine gives the active orders of the caller,"));
        }
    }

    [Test]
    public async Task Each_update_with_a_full_output_gives_an_event()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        // The first sighting of a full output gives an event too.
        await UploadAsync(factory, Refinery(T1, Diesel(6000)));
        await reader.NextAsync();
        await UploadAsync(factory, Refinery(T2, Diesel(5000)));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);

        await UploadAsync(factory, Refinery(T3, Diesel(6000)));

        var received = await reader.NextAsync();
        var data = received.Body.GetProperty("data");
        var message = data.GetProperty("message");
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(received.Body);
            Assert.That(
                received.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Guild}", RefineryWorkflow.FullType))
            );
            Assert.That(
                message.GetProperty("text").GetString(),
                Does.EndWith($": squad {Squad} output full: Diesel (6000)")
            );
            Assert.That(
                message.GetProperty("reference").GetString(),
                Does.StartWith("refinery:").And.EndWith($":squad-{Squad}:Diesel")
            );
            Assert.That(
                message.GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
            Assert.That(data.GetProperty("access").GetString(), Is.EqualTo("squad"));
            Assert.That(data.GetProperty("squad_id").GetInt32(), Is.EqualTo(Squad));
            Assert.That(data.GetProperty("user_id").GetString(), Is.EqualTo($"{User}"));
            Assert.That(data.GetProperty("refined").GetInt32(), Is.EqualTo(6000));
            Assert.That(data.GetProperty("limit").GetInt32(), Is.EqualTo(6000));
        }

        // An unchanged full output gives an event again.
        await UploadAsync(factory, Refinery(T3.AddHours(1), Diesel(6000)));
        Assert.That(
            (await reader.NextAsync()).Subject,
            Is.EqualTo(EventPublisher.Subject($"{Guild}", RefineryWorkflow.FullType))
        );
    }

    private static RefineryWorkflow Workflow() => new(null!, null!, null!, null!);

    private static PinnedRefinery Diesel(int refined) => new(Squad, [(1, 100, refined, 120)], []);

    private static PinnedRefinery Salvage(int source, int seconds) =>
        new(Squad, [(0, source, 0, seconds)], []);

    private static Pinned Refinery(DateTimeOffset seen, PinnedRefinery refinery, float x = 0.25f) =>
        new("OriginHex", x, 0.75f, "Refinery", seen, [], Refinery: refinery);
}
