using System.Text.Json;
using Custos.Server.Catalog;
using Custos.Server.Events;
using Custos.Server.Pins.Factories;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Events;

/// <summary>The events of the production requests (issue #290). They need Docker for the
/// broker.</summary>
public sealed class RequestEventTests
{
    private static readonly TargetActor Actor = new(User, "test");

    private static readonly byte Rifle = (byte)
        FactoryVersions.MassProductionVersion.Categories[0].Items.ToList().IndexOf("RifleC");

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartBrokerAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopBrokerAsync() => await _broker.DisposeAsync();

    [Test]
    public async Task A_new_request_is_an_alert_and_a_cancel_replaces_it()
    {
        using var factory = await StartAsync();
        await using var reader = await _broker.ReadAsync();

        var created = await SetAsync(factory, "RifleC", 3, 1);
        await RequestsAsync(factory, r =>
            r.CancelAsync((long)Guild, created.RequestId, Actor, default)
        );

        var first = await NextAsync(reader, RequestEvents.CreatedType);
        var cancelled = await NextAsync(reader, RequestEvents.CancelledType);
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(first);
            SpecSchemas.AssertEvent(cancelled);
            AssertMessage(
                first,
                "MPF Order Test Rifle: 3 queues of 9 crates, rank 1",
                EventMessage.AlertKind
            );
            AssertMessage(cancelled, "MPF Order Test Rifle: cancelled at 0/3 queues");
            var data = first.GetProperty("data");
            Assert.That(data.GetProperty("guild_id").GetString(), Is.EqualTo($"{Guild}"));
            Assert.That(data.GetProperty("war").GetInt32(), Is.EqualTo(142));
            Assert.That(
                data.GetProperty("request_id").GetString(),
                Is.EqualTo($"{created.RequestId}")
            );
            Assert.That(data.GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(data.GetProperty("code_name").GetString(), Is.EqualTo("RifleC"));
            Assert.That(data.GetProperty("name").GetString(), Is.EqualTo("Test Rifle"));
            Assert.That(data.GetProperty("rank").GetInt32(), Is.EqualTo(1));
            Assert.That(data.GetProperty("indefinite").GetBoolean(), Is.False);
            Assert.That(data.GetProperty("state").GetString(), Is.EqualTo("open"));
            Assert.That(data.GetProperty("user_id").GetString(), Is.EqualTo($"{User}"));
            Assert.That(
                cancelled.GetProperty("data").GetProperty("state").GetString(),
                Is.EqualTo("cancelled")
            );
        }
    }

    [Test]
    public async Task Each_full_queue_gives_the_progress_and_the_last_names_the_contributors()
    {
        using var factory = await StartAsync();
        await using var reader = await _broker.ReadAsync();
        var created = await SetAsync(factory, "RifleC", 2, null);
        var seen = DateTimeOffset.UtcNow.AddMinutes(1);

        await UploadAsync(factory, FactoryBatches(seen, (0, 3600, Crates(Rifle, 9))));
        await UploadAsync(factory, FactoryBatches(seen.AddMinutes(1), (0, 7200, Crates(Rifle, 9))));

        var progress = await NextAsync(reader, RequestEvents.ProgressType);
        var fulfilled = await NextAsync(reader, RequestEvents.FulfilledType);
        var data = fulfilled.GetProperty("data");
        var contributor = data.GetProperty("contributors").EnumerateArray().Single();
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(progress);
            SpecSchemas.AssertEvent(fulfilled);
            AssertMessage(progress, $"MPF Order Test Rifle: 1/2 queues (+1 Member {User})");
            AssertMessage(fulfilled, $"MPF Order Test Rifle: done, 2/2 queues (Member {User} 2)");
            Assert.That(
                progress
                    .GetProperty("data")
                    .GetProperty("message")
                    .GetProperty("reference")
                    .GetString(),
                Is.EqualTo($"request:{created.RequestId}")
            );
            Assert.That(data.GetProperty("state").GetString(), Is.EqualTo("fulfilled"));
            Assert.That(data.GetProperty("done").GetInt32(), Is.EqualTo(2));
            Assert.That(data.GetProperty("user_id").GetString(), Is.EqualTo($"{User}"));
            Assert.That(contributor.GetProperty("user_id").GetString(), Is.EqualTo($"{User}"));
            Assert.That(contributor.GetProperty("queues").GetInt32(), Is.EqualTo(2));
        }
    }

    [Test]
    public void The_text_of_a_fulfilled_request_names_at_most_five_contributors()
    {
        var events = new RequestEvents(null!, GameCatalog.Empty, null!, null!);
        List<RequestContributor> contributors =
        [
            .. Enumerable.Range(1, 6).Select(i => new RequestContributor((ulong)i, 7 - i)),
            new(null, 1),
        ];
        var request = new RequestRecord(
            Guid.NewGuid(),
            142,
            "Vehicles",
            "TruckC",
            22,
            22,
            null,
            RequestState.Fulfilled,
            DateTimeOffset.UtcNow,
            User,
            DateTimeOffset.UtcNow,
            null,
            contributors
        );
        var names = new Dictionary<ulong, string?> { [1] = "Alpha", [2] = "Bravo" };

        var text = events.Text(new RequestOutcome(RequestChange.Fulfilled, request), null, names);

        Assert.That(
            text,
            Is.EqualTo(
                "MPF Order TruckC: done, 22/22 queues "
                    + "(Alpha 6, Bravo 5, unknown 4, unknown 3, unknown 2, +2 more)"
            )
        );
    }

    [Test]
    public void The_texts_of_an_indefinite_request_have_no_goal()
    {
        var events = new RequestEvents(null!, GameCatalog.Empty, null!, null!);
        var request = new RequestRecord(
            Guid.NewGuid(),
            142,
            "Vehicles",
            "TruckC",
            null,
            3,
            1,
            RequestState.Open,
            DateTimeOffset.UtcNow,
            User,
            null,
            null,
            []
        );
        var none = new Dictionary<ulong, string?>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                events.Text(new RequestOutcome(RequestChange.Created, request), User, none),
                Is.EqualTo("MPF Order TruckC: queues of 5 crates, no limit, rank 1")
            );
            Assert.That(
                events.Text(new RequestOutcome(RequestChange.Counted, request), null, none),
                Is.EqualTo("MPF Order TruckC: 3 queues (+1)")
            );
        }
    }

    /// <summary>The server with the broker, after an upload that records the war.</summary>
    private async Task<CustosFactory> StartAsync()
    {
        var factory = Factory(_broker.ConnectionString);
        await UploadAsync(factory, FactoryBatches(FakeWarApi.War142.StartedAt!.Value.AddDays(1)));
        return factory;
    }

    private static async Task<RequestRecord> SetAsync(
        CustosFactory factory,
        string item,
        int queues,
        int? rank
    )
    {
        var result = await RequestsAsync(factory, r =>
            r.SetAsync((long)Guild, item, queues, rank, Actor, default)
        );
        Assert.That(result.Refusal, Is.Null);
        return result.Value!.Request;
    }

    private static async Task<T> RequestsAsync<T>(
        CustosFactory factory,
        Func<ProductionRequests, Task<T>> call
    )
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<ProductionRequests>());
    }

    private static void AssertMessage(
        JsonElement received,
        string text,
        string kind = EventMessage.EventKind
    )
    {
        var message = received.GetProperty("data").GetProperty("message");
        Assert.That(message.GetProperty("text").GetString(), Is.EqualTo(text));
        Assert.That(message.GetProperty("kind").GetString(), Is.EqualTo(kind));
    }
}
