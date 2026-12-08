using Custos.Server.Events;
using Custos.Server.Pins.Factories;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The production queues and the orders of the factories (issues #218, #261, and
/// #289). The events need Docker for the broker.</summary>
public sealed class FactoryWorkflowTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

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
        var content = new FactoryWorkflow(null!, null!, null!, null!).Read(
            Parse(Pin(T1, values, codeName))
        )!;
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

        Assert.That(new FactoryWorkflow(null!, null!, null!, null!).Read(item), Is.Null);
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

    [Test]
    public async Task Each_refresh_of_a_mass_production_factory_announces_the_free_places()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        byte[] values = [2, 1, 1, 1, 0, 1, 25];
        await UploadAsync(factory, Pin(T1, values, FactoryWorkflow.MassProduction));

        var free = await NextAsync(reader, FactoryWorkflow.FreeType);
        var data = free.GetProperty("data");
        var message = data.GetProperty("message");
        var categories = data.GetProperty("categories").EnumerateArray().ToList();
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(free);
            Assert.That(
                message.GetProperty("text").GetString(),
                Does.EndWith(
                    ": free places: Small Arms 23, Heavy Arms 24, Heavy Ammunition 24, "
                        + "Supplies 24, Uniforms 25, Vehicles 24"
                )
            );
            Assert.That(
                message.GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
            Assert.That(
                message.GetProperty("reference").GetString(),
                Is.EqualTo($"factory:{data.GetProperty("structure_id").GetString()}")
            );
            Assert.That(data.GetProperty("version").GetString(), Is.EqualTo("mass_production.1"));
            Assert.That(categories, Has.Count.EqualTo(7));
            Assert.That(categories[6].GetProperty("name").GetString(), Is.EqualTo("Structures"));
            Assert.That(categories[6].GetProperty("free").GetInt32(), Is.Zero);
        }

        // An unchanged state gives an event again.
        await UploadAsync(factory, Pin(T2, values, FactoryWorkflow.MassProduction));
        await NextAsync(reader, FactoryWorkflow.FreeType);
    }

    [Test]
    public async Task Full_queues_of_a_mass_production_factory_give_no_free_places()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(
            factory,
            Pin(T1, [25, 25, 25, 25, 25, 25, 25], FactoryWorkflow.MassProduction)
        );

        var message = (await NextAsync(reader, FactoryWorkflow.FreeType))
            .GetProperty("data")
            .GetProperty("message");

        Assert.That(message.GetProperty("text").GetString(), Does.EndWith(": no free places"));
    }

    [Test]
    public async Task A_factory_gives_no_event()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Pin(T1, [0, 0, 0, 1, 0, 0, 0]));
        await UploadAsync(
            factory,
            Pin(T2, [2, 1, 1, 1, 0, 1, 1], FactoryWorkflow.MassProduction) with
            {
                X = 0.5f,
            }
        );

        // The first event is the one of the Mass Production Factory.
        var data = (await NextAsync(reader, FactoryWorkflow.FreeType)).GetProperty("data");

        Assert.That(data.GetProperty("version").GetString(), Is.EqualTo("mass_production.1"));
    }

    /// <summary>The samples of issue #289, which the Maintainer confirmed: the category and the
    /// position of the item in an order.</summary>
    [TestCase("MassProduction", 0, 7, "GrenadeC")]
    [TestCase("MassProduction", 1, 26, "HEGrenade")]
    [TestCase("MassProduction", 1, 27, "StickyBomb")]
    [TestCase("MassProduction", 2, 5, "LightArtilleryAmmo")]
    [TestCase("MassProduction", 3, 0, "MaintenanceSupplies")]
    [TestCase("MassProduction", 5, 7, "FieldMGC")]
    [TestCase("MassProduction", 5, 26, "FlatbedTruck")]
    [TestCase("MassProduction", 5, 44, "TruckC")]
    [TestCase("MassProduction", 6, 0, "MaterialPlatform")]
    [TestCase("MassProduction", 6, 1, "ResourceContainer")]
    [TestCase("Factory", 3, 1, "BarbedwireMaterials")]
    public void Version_gives_the_item_of_an_order(
        string codeName,
        byte category,
        byte item,
        string expected
    )
    {
        var pin = Pin(T1, new byte[7], codeName) with
        {
            FactoryEntries = [(category, 64800, [item, item])],
        };
        var content = new FactoryWorkflow(null!, null!, null!, null!).Read(Parse(pin))!;
        var entry = content.Entries.Single();
        var version = FactoryVersions.Select(codeName, content.Orders.Count, 142);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.Category, Is.EqualTo(category));
            Assert.That(entry.Seconds, Is.EqualTo(64800));
            Assert.That(entry.Items, Is.EqualTo(new[] { item, item }));
            Assert.That(
                FactoryVersion.ItemCodeName(version, entry.Category, entry.Items[0]),
                Is.EqualTo(expected)
            );
        }
    }

    [Test]
    public async Task Upload_keeps_an_order_of_the_player_with_the_estimate_of_its_end()
    {
        using var factory = Factory();
        await UploadAsync(factory, Orders(T1, (0, 3600, Crates(7, 9))));
        await UploadAsync(factory, Orders(T2, (0, 0, Crates(7, 9))));

        await using var db = factory.CreateDb();
        var order = await db.FactoryOrders.SingleAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(order.Category, Is.EqualTo("Small Arms"));
            Assert.That(order.CodeName, Is.EqualTo("GrenadeC"));
            Assert.That(order.Crates, Is.EqualTo(9));
            Assert.That(order.Version, Is.EqualTo("mass_production.1"));
            Assert.That(order.DiscordUserId, Is.EqualTo((long)User));
            Assert.That(order.StartedAt, Is.EqualTo(T1));
            // The estimate stays the one of the first sighting.
            Assert.That(order.FinishedAt, Is.EqualTo(T1.AddHours(1)));
            Assert.That(order.LastSeenAt, Is.EqualTo(T2));
            Assert.That(order.LastSeconds, Is.Zero);
        }
    }

    [Test]
    public async Task More_seconds_or_other_items_start_a_new_order()
    {
        using var factory = Factory();
        await UploadAsync(factory, Orders(T1, (0, 3600, Crates(7, 9))));
        await UploadAsync(factory, Orders(T2, (0, 7200, Crates(7, 9))));
        await UploadAsync(factory, Orders(T3, (0, 600, [.. Crates(8, 4), .. Crates(7, 5)])));
        // A sighting that is not newer changes nothing.
        await UploadAsync(factory, Orders(T2, (0, 60, Crates(9, 1))));

        await using var db = factory.CreateDb();
        var orders = await db
            .FactoryOrders.OrderBy(o => o.StartedAt)
            .ThenBy(o => o.Item)
            .Select(o => new
            {
                o.StartedAt,
                o.CodeName,
                o.Crates,
            })
            .ToListAsync();
        Assert.That(
            orders,
            Is.EqualTo(
                new[]
                {
                    new
                    {
                        StartedAt = T1,
                        CodeName = (string?)"GrenadeC",
                        Crates = (short)9,
                    },
                    new
                    {
                        StartedAt = T2,
                        CodeName = (string?)"GrenadeC",
                        Crates = (short)9,
                    },
                    new
                    {
                        StartedAt = T3,
                        CodeName = (string?)"GrenadeC",
                        Crates = (short)5,
                    },
                    new
                    {
                        StartedAt = T3,
                        CodeName = (string?)"GrenadeW",
                        Crates = (short)4,
                    },
                }
            )
        );
    }

    [Test]
    public async Task Find_structures_shows_my_active_orders()
    {
        using var factory = Factory();
        // The section uses the time of the request, so the upload is one minute old.
        var seen = DateTimeOffset.UtcNow.AddMinutes(-1);
        await UploadAsync(
            factory,
            Orders(seen, (0, 3600, Crates(7, 9)), (5, 30, Crates(7, 5)), (6, 600, []))
        );

        var (section, legend) = await FindSectionAsync(factory, "factory");

        // The vehicles ended 30 seconds after the sighting, and an empty order is no order.
        var order = section.GetProperty("mine").EnumerateArray().Single();
        var item = order.GetProperty("items").EnumerateArray().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(order.GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(item.GetProperty("code_name").GetString(), Is.EqualTo("GrenadeC"));
            // The tests have no catalog: the name is the code name.
            Assert.That(item.GetProperty("name").GetString(), Is.EqualTo("GrenadeC"));
            Assert.That(item.GetProperty("crates").GetInt32(), Is.EqualTo(9));
            Assert.That(
                order.GetProperty("estimated_finish_at").GetDateTimeOffset(),
                Is.EqualTo(seen.AddHours(1)).Within(TimeSpan.FromSeconds(1))
            );
            Assert.That(legend, Does.Contain("mine gives the active orders of the caller"));
        }
    }

    [Test]
    public async Task A_new_order_gives_a_point_for_each_crate_on_the_production_board()
    {
        using var factory = Factory();
        await UploadAsync(factory, Orders(T1, (0, 3600, Crates(7, 9)), (5, 600, Crates(26, 5))));
        // The same order gives no points again.
        await UploadAsync(factory, Orders(T2, (0, 0, Crates(7, 9))));

        await using (var db = factory.CreateDb())
        {
            var points = await db
                .MemberPoints.OrderBy(p => p.Board)
                .Select(p => new { p.Board, p.Points })
                .ToListAsync();
            Assert.That(
                points,
                Is.EqualTo(
                    new[]
                    {
                        new { Board = "production", Points = 14L },
                        new { Board = "production/Small Arms", Points = 9L },
                        new { Board = "production/Vehicles", Points = 5L },
                    }
                )
            );
        }

        var all = await BoardAsync(factory, null);
        var vehicles = await BoardAsync(factory, "Vehicles");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(all.Rows.Single().Points, Is.EqualTo(14));
            Assert.That(all.Rows.Single().UserId, Is.EqualTo(User));
            Assert.That(vehicles.Rows.Single().Points, Is.EqualTo(5));
            Assert.That(vehicles.Rows.Single().TotalPoints, Is.EqualTo(5));
            Assert.That(vehicles.Category, Is.EqualTo("Vehicles"));
        }
    }

    [Test]
    public async Task An_item_that_the_version_does_not_know_has_no_code_name()
    {
        using var factory = Factory();
        await UploadAsync(factory, Orders(T1, (5, 600, Crates(200, 5))));

        await using var db = factory.CreateDb();
        var order = await db.FactoryOrders.SingleAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(order.Category, Is.EqualTo("Vehicles"));
            Assert.That(order.Item, Is.EqualTo(200));
            Assert.That(order.CodeName, Is.Null);
        }
    }

    private static Pinned Pin(DateTimeOffset seen, byte[] values, string codeName = "Factory") =>
        new("OriginHex", 0.25f, 0.75f, codeName, seen, [], Values: values);

    /// <summary>The production board of the current war.</summary>
    private static async Task<Standings> BoardAsync(CustosFactory factory, string? category)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope
            .ServiceProvider.GetRequiredService<Leaderboard>()
            .GetAsync(
                Guild,
                LeaderboardBoard.Production,
                category,
                LeaderboardPeriod.War,
                User,
                default
            );
        return result.Standings ?? throw new AssertionException(result.Refusal!);
    }

    /// <summary>A Mass Production Factory with the orders of the player.</summary>
    private static Pinned Orders(
        DateTimeOffset seen,
        params (byte Category, ushort Duration, byte[] Items)[] entries
    ) =>
        Pin(seen, [1, 0, 0, 0, 0, 0, 0], FactoryWorkflow.MassProduction) with
        {
            FactoryEntries = entries,
        };

    private static byte[] Crates(byte item, int count) => [.. Enumerable.Repeat(item, count)];
}
