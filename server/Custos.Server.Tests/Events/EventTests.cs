using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Custos.Server.Discord;
using Custos.Server.Events;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using static Custos.Server.Tests.Infrastructure.UploadRequests;

namespace Custos.Server.Tests.Events;

/// <summary>The events of the server on the broker (optio/docs/producers.md). Needs
/// Docker.</summary>
public sealed class EventTests
{
    private const ulong Reader = 300000000000000001;
    private const ulong Sharer = 300000000000000002;
    private const ulong ReaderRole = 300000000000000011;
    private const ulong SharerRole = 300000000000000012;
    private const string Stockpile = "ATLAS REC";
    private static readonly DateTimeOffset Seen = FakeWarApi.War142.StartedAt!.Value.AddDays(1);

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    [Test]
    public async Task Change_gives_an_event_with_the_policy_of_the_origin_and_of_each_reader_guild()
    {
        using var factory = new CustosFactory(events: _broker.ConnectionString);
        await ShareAsync(factory);
        await using var reader = await _broker.ReadAsync();

        await UploadAsync(factory, Sharer, 5, Seen);

        var events = new[] { await reader.NextAsync(), await reader.NextAsync() }
            .OrderBy(e => e.Subject)
            .ToList();
        using var db = factory.CreateDb();
        var stockpile = await db.Stockpiles.SingleAsync(s => s.GuildId == (long)Sharer);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                events.Select(e => e.Subject),
                Is.EqualTo(
                    new[]
                    {
                        $"events.custos.{Reader}.stockpile.changed",
                        $"events.custos.{Sharer}.stockpile.changed",
                    }
                )
            );
            foreach (
                var (received, guild, role) in events.Zip(
                    [(Reader, ReaderRole), (Sharer, SharerRole)],
                    (e, g) => (e, g.Item1, g.Item2)
                )
            )
            {
                SpecSchemas.AssertEvent(received.Body);
                Assert.That(received.ContentType, Is.EqualTo(EventPublisher.ContentType));
                Assert.That(
                    received.MessageId,
                    Is.EqualTo(received.Body.GetProperty("id").GetString())
                );
                Assert.That(received.Body.GetProperty("source").GetString(), Is.EqualTo("custos"));
                var data = received.Body.GetProperty("data");
                var policy = data.GetProperty("policy");
                Assert.That(policy.GetProperty("guild").GetString(), Is.EqualTo($"{guild}"));
                Assert.That(Strings(policy.GetProperty("roles")), Is.EqualTo(new[] { $"{role}" }));
                Assert.That(data.GetProperty("guild_id").GetString(), Is.EqualTo($"{guild}"));
                Assert.That(data.GetProperty("origin_guild").GetString(), Is.EqualTo($"{Sharer}"));
                Assert.That(
                    data.GetProperty("stockpile_id").GetString(),
                    Is.EqualTo(stockpile.StockpileId.ToString())
                );
                Assert.That(data.GetProperty("stockpile_name").GetString(), Is.EqualTo(Stockpile));
                Assert.That(data.GetProperty("war").GetInt32(), Is.EqualTo(142));
                Assert.That(
                    data.GetProperty("message").GetProperty("text").GetString(),
                    Does.EndWith($", {Stockpile}: new, 1 item")
                );
                Assert.That(
                    data.GetProperty("message").GetProperty("reference").GetString(),
                    Is.EqualTo($"stockpile:{stockpile.StockpileId}")
                );
            }
        }
    }

    [Test]
    public async Task Text_gives_the_change_with_the_label_that_each_guild_sees()
    {
        using var factory = new CustosFactory(events: _broker.ConnectionString);
        await ShareAsync(factory);
        await using var reader = await _broker.ReadAsync();
        // The reader guild has its own record of the structure, with its own label.
        await UploadAsync(factory, Reader, 1, Seen);
        await reader.NextAsync();
        using (var db = factory.CreateDb())
        {
            await db
                .Structures.Where(s => s.GuildId == (long)Reader)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Label, "Reader Depot"));
        }
        await UploadAsync(factory, Sharer, 5, Seen);
        await reader.NextAsync();
        await reader.NextAsync();

        await UploadAsync(factory, Sharer, 7, Seen.AddHours(1));

        var texts = new[] { await reader.NextAsync(), await reader.NextAsync() }.ToDictionary(
            e => e.Subject,
            e => e.Body.GetProperty("data").GetProperty("message").GetProperty("text").GetString()
        );
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                texts[EventPublisher.Subject($"{Reader}", StockpileEvents.Type)],
                Is.EqualTo($"Reader Depot, {Stockpile}\nTest Rifle +2 (7)")
            );
            Assert.That(
                texts[EventPublisher.Subject($"{Sharer}", StockpileEvents.Type)],
                Does.EndWith("\nTest Rifle +2 (7)")
            );
            Assert.That(
                texts[EventPublisher.Subject($"{Sharer}", StockpileEvents.Type)],
                Does.Not.StartWith("Reader Depot")
            );
        }
    }

    [Test]
    public async Task Text_uses_the_targets_of_the_guild_else_of_the_guild_of_the_upload()
    {
        using var factory = new CustosFactory(events: _broker.ConnectionString);
        await ShareAsync(factory);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Sharer, 5, Seen);
        await reader.NextAsync();
        await reader.NextAsync();
        await SetTargetAsync(factory, Sharer, 10);

        await UploadAsync(factory, Sharer, 7, Seen.AddHours(1));
        var first = await TextsAsync(reader);
        await SetTargetAsync(factory, Reader, 3);
        await UploadAsync(factory, Sharer, 8, Seen.AddHours(2));
        var second = await TextsAsync(reader);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first[Sharer], Does.EndWith("\nTest Rifle +2 (7/10, low!)"));
            Assert.That(first[Reader], Does.EndWith("\nTest Rifle +2 (7/10, low!)"));
            Assert.That(second[Sharer], Does.EndWith("\nTest Rifle +1 (8/10, low!)"));
            Assert.That(second[Reader], Does.EndWith("\nTest Rifle +1 (8/3)"));
        }
    }

    [Test]
    public async Task Entry_below_and_back_at_the_minimum_gives_a_low_and_a_restocked_event()
    {
        using var factory = new CustosFactory(events: _broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Reader, 50, Seen);
        await reader.NextAsync();
        await SetTargetAsync(factory, Reader, 40);

        await UploadAsync(factory, Reader, 30, Seen.AddHours(1));
        var changed = await reader.NextAsync();
        var low = await reader.NextAsync();
        await UploadAsync(factory, Reader, 20, Seen.AddHours(2));
        await reader.NextAsync();
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);
        await UploadAsync(factory, Reader, 45, Seen.AddHours(3));
        await reader.NextAsync();
        var restocked = await reader.NextAsync();

        using var db = factory.CreateDb();
        var stockpile = await db.Stockpiles.Select(s => s.StockpileId).SingleAsync();
        using (Assert.EnterMultipleScope())
        {
            foreach (var received in new[] { low, restocked })
            {
                SpecSchemas.AssertEvent(received.Body);
                Assert.That(
                    Message(received).GetProperty("reference").GetString(),
                    Is.EqualTo($"stockpile.low:{stockpile}")
                );
            }
            Assert.That(Kind(low), Is.EqualTo(EventMessage.AlertKind));
            Assert.That(Kind(restocked), Is.EqualTo(EventMessage.EventKind));
            Assert.That(Kind(changed), Is.EqualTo(EventMessage.EventKind));
            Assert.That(
                low.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Reader}", LevelText.LowType))
            );
            Assert.That(
                Message(low).GetProperty("text").GetString(),
                Does.EndWith($", {Stockpile}: below the minimum\nTest Rifle (30/40, low!)")
            );
            var entry = low.Body.GetProperty("data").GetProperty("low")[0];
            Assert.That(entry.GetProperty("code_name").GetString(), Is.EqualTo("RifleC"));
            Assert.That(entry.GetProperty("total").GetInt32(), Is.EqualTo(30));
            Assert.That(entry.GetProperty("minimum").GetInt32(), Is.EqualTo(40));
            Assert.That(
                restocked.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Reader}", LevelText.RestockedType))
            );
            Assert.That(
                Message(restocked).GetProperty("text").GetString(),
                Does.EndWith($", {Stockpile}: restocked\nTest Rifle (45/40)")
            );
            Assert.That(
                restocked.Body.GetProperty("data").GetProperty("restocked").GetArrayLength(),
                Is.EqualTo(1)
            );
        }
    }

    [Test]
    public async Task Upload_without_a_stockpile_change_gives_no_event()
    {
        using var factory = new CustosFactory(events: _broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Reader, 5, Seen);
        await reader.NextAsync();

        await UploadAsync(factory, Reader, 5, Seen.AddHours(1));

        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);
    }

    [Test]
    public async Task Upload_succeeds_when_the_broker_does_not_answer_and_the_event_is_counted()
    {
        // Nothing listens on port 1.
        using var factory = new CustosFactory(events: "nats://custos:custos@127.0.0.1:1");
        using var events = new MetricCollector<long>(
            factory.Services.GetRequiredService<Meter>(),
            ServerMetrics.Events
        );
        var watch = Stopwatch.StartNew();

        await UploadAsync(factory, Reader, 5, Seen);

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        await events.WaitForMeasurementsAsync(1, TimeSpan.FromSeconds(30));
        Assert.That(
            events.GetMeasurementSnapshot().Select(m => m.Tags[ServerMetrics.OutcomeTag]),
            Is.EqualTo(new[] { "failed" })
        );
    }

    [Test]
    public async Task Event_without_a_stream_is_counted()
    {
        await using var noStream = await Broker.StartAsync(stream: false);
        using var factory = new CustosFactory(events: noStream.ConnectionString);
        using var events = new MetricCollector<long>(
            factory.Services.GetRequiredService<Meter>(),
            ServerMetrics.Events
        );

        await UploadAsync(factory, Reader, 5, Seen);

        await events.WaitForMeasurementsAsync(1, TimeSpan.FromSeconds(30));
        Assert.That(
            events.GetMeasurementSnapshot().Select(m => m.Tags[ServerMetrics.OutcomeTag]),
            Is.EqualTo(new[] { "no_stream" })
        );
    }

    /// <summary>The texts of the next two events, by guild.</summary>
    private static async Task<Dictionary<ulong, string?>> TextsAsync(Broker.StreamReader reader) =>
        new[] { await reader.NextAsync(), await reader.NextAsync() }.ToDictionary(
            e => ulong.Parse(e.Body.GetProperty("data").GetProperty("guild_id").GetString()!),
            e => e.Body.GetProperty("data").GetProperty("message").GetProperty("text").GetString()
        );

    /// <summary>Sets the minimum of loose rifles in the stockpile of <see cref="Sharer"/>, in the
    /// targets of <paramref name="guild"/>.</summary>
    private static async Task SetTargetAsync(CustosFactory factory, ulong guild, int minimum)
    {
        Guid stockpile;
        using (var db = factory.CreateDb())
            stockpile = await db.Stockpiles.Select(s => s.StockpileId).FirstAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope
            .ServiceProvider.GetRequiredService<StockpileTargets>()
            .SetAsync(
                (long)guild,
                stockpile,
                [new TargetEntry("RifleC", false, minimum)],
                TargetMode.Replace,
                new TargetActor(1, "test"),
                default
            );
        Assert.That(result.Refusal, Is.Null);
    }

    private static JsonElement Message(Broker.Received received) =>
        received.Body.GetProperty("data").GetProperty("message");

    private static string? Kind(Broker.Received received) =>
        Message(received).GetProperty("kind").GetString();

    private static string?[] Strings(JsonElement array) =>
        [.. array.EnumerateArray().Select(e => e.GetString())];

    private static async Task ShareAsync(CustosFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<GuildSettingsStore>();
        await settings.SaveAsync(
            Sharer,
            GuildSettings.Default with
            {
                Access = new AccessSettings { ReadRoleIds = [SharerRole] },
                Sharing = new SharingSettings { ReadGuildIds = [Reader] },
            },
            1,
            "test",
            default
        );
        await settings.SaveAsync(
            Reader,
            GuildSettings.Default with
            {
                Access = new AccessSettings { ReadRoleIds = [ReaderRole] },
            },
            1,
            "test",
            default
        );
    }

    private static async Task UploadAsync(
        CustosFactory factory,
        ulong guild,
        short rifles,
        DateTimeOffset seen
    )
    {
        using var client = factory.CreateAuthorizedClient(guild: guild.ToString());
        var file = MapDataWriter.File(
            new Pinned(
                "OriginHex",
                0.25f,
                0.75f,
                "StorageFacility",
                seen,
                [],
                [(Stockpile, [("Items", "RifleC", rifles)])]
            )
        );
        using var response = await client.PostAsync(UploadPath, Body(file));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
