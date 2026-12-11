using System.Net;
using Custos.Server.Pins.Factories;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Storage;

/// <summary>The production requests and the full queues that count for them (issue #290). The
/// server has no Discord, so an upload keeps the Discord user of its token.</summary>
public sealed class ProductionRequestTests
{
    private const long Guild = CustosFactory.GuildId;
    private const ulong Alpha = 400000000000000001;
    private const ulong Bravo = 400000000000000002;

    private static readonly TargetActor Actor = new(Alpha, "test");

    private static readonly byte Rifle = (byte)
        FactoryVersions.MassProductionVersion.Categories[0].Items.ToList().IndexOf("RifleC");

    private const byte Truck = 44;

    private CustosFactory _factory = null!;

    /// <summary>A sighting after the creation of the requests of a test.</summary>
    private DateTimeOffset _seen;

    [SetUp]
    public async Task SetUp()
    {
        _factory = new CustosFactory();
        // The first upload records the war.
        await UploadAsAsync(FactoryBatches(FakeWarApi.War142.StartedAt!.Value.AddDays(1)));
        _seen = DateTimeOffset.UtcNow.AddMinutes(1);
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Set_creates_a_request_and_then_changes_the_open_request_of_the_item()
    {
        var created = await SetAsync("riflec", 2, 1);
        var changed = await SetAsync("Test Rifle", 3, null);

        var open = await RequestsAsync(r => r.ListAsync(Guild, RequestState.Open, null, default));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(created.Change, Is.EqualTo(RequestChange.Created));
            Assert.That(created.Request.Category, Is.EqualTo("Small Arms"));
            Assert.That(created.Request.CodeName, Is.EqualTo("RifleC"));
            Assert.That(created.Request.Rank, Is.EqualTo(1));
            Assert.That(created.Request.War, Is.EqualTo(142));
            Assert.That(created.Request.CreatedBy, Is.EqualTo(Alpha));
            Assert.That(created.Request.QueueCrates, Is.EqualTo(9));
            Assert.That(changed.Change, Is.EqualTo(RequestChange.Updated));
            Assert.That(changed.Request.RequestId, Is.EqualTo(created.Request.RequestId));
            Assert.That(changed.Request.Queues, Is.EqualTo(3));
            Assert.That(changed.Request.Rank, Is.Null);
            Assert.That(open!.Single().RequestId, Is.EqualTo(created.Request.RequestId));
        }
    }

    [TestCase("Rifle", 1, null, "matches more than one item")]
    [TestCase("Nothing", 1, null, "No item of the Mass Production Factory matches")]
    [TestCase("Bandages", 1, null, "No item of the Mass Production Factory matches")]
    [TestCase("RifleC", 0, null, "An MPF order has 1 or more queues.")]
    [TestCase("RifleC", 1, 0, "The rank must be 1 or more.")]
    public async Task Set_refuses_an_unknown_item_and_values_out_of_range(
        string item,
        int? queues,
        int? rank,
        string refusal
    )
    {
        var result = await RequestsAsync(r =>
            r.SetAsync(Guild, item, queues, rank, Actor, default)
        );

        Assert.That(result.Refusal, Does.Contain(refusal));
    }

    [Test]
    public async Task Only_a_full_queue_of_a_mass_production_factory_counts()
    {
        var rifles = (await SetAsync("RifleC", 3, null)).Request;
        var trucks = (await SetAsync("TruckC", 1, null)).Request;

        // A full queue of each item.
        await UploadAsAsync(
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9)), (5, 600, Crates(Truck, 5)))
        );
        // The same batch again, a partial batch, and a mixed batch.
        await UploadAsAsync(FactoryBatches(_seen.AddMinutes(1), (0, 3000, Crates(Rifle, 9))));
        await UploadAsAsync(FactoryBatches(_seen.AddMinutes(2), (0, 3600, Crates(Rifle, 8))));
        await UploadAsAsync(
            FactoryBatches(_seen.AddMinutes(3), (0, 3600, [.. Crates(Rifle, 8), 7]))
        );
        // A full batch of a Factory.
        await UploadAsAsync(
            FactoryBatches(_seen.AddMinutes(4), (0, 3600, Crates(Rifle, 4))) with
            {
                CodeName = "Factory",
            }
        );

        using (Assert.EnterMultipleScope())
        {
            var rifle = await FindAsync(rifles.RequestId);
            Assert.That(rifle.Done, Is.EqualTo(1));
            Assert.That(rifle.State, Is.EqualTo(RequestState.Open));
            var truck = await FindAsync(trucks.RequestId);
            Assert.That(truck.Done, Is.EqualTo(1));
            Assert.That(truck.State, Is.EqualTo(RequestState.Fulfilled));
            Assert.That(truck.ClosedBy, Is.Null);
            Assert.That(truck.ClosedAt, Is.Not.Null);
        }
    }

    [Test]
    public async Task The_last_queue_fulfils_the_request_and_names_who_fulfilled_it()
    {
        var request = (await SetAsync("RifleC", 4, null)).Request;

        // Two factories of Alpha in one upload, one of Bravo, and one without a Discord user.
        await UploadAsAsync(
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))),
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))) with
            {
                X = 0.5f,
            }
        );
        await UploadAsAsync(Bravo, "bravo", FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))));
        await UploadAsAsync(null, "nobody", FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))));
        // After the goal, a new full queue counts for no request.
        await UploadAsAsync(
            Bravo,
            "bravo",
            FactoryBatches(_seen.AddMinutes(1), (0, 7200, Crates(Rifle, 9)))
        );

        var found = await FindAsync(request.RequestId);
        var mine = await RequestsAsync(r => r.ListAsync(Guild, null, Bravo, default));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(found.State, Is.EqualTo(RequestState.Fulfilled));
            Assert.That(found.Done, Is.EqualTo(4));
            Assert.That(
                found.Contributors,
                Is.EqualTo(new RequestContributor[] { new(Alpha, 2), new(Bravo, 1), new(null, 1) })
            );
            Assert.That(mine!.Single().RequestId, Is.EqualTo(request.RequestId));
            Assert.That(
                await RequestsAsync(r => r.ListAsync(Guild, null, 400000000000000003, default)),
                Is.Empty
            );
        }
    }

    [Test]
    public async Task A_batch_before_the_request_does_not_count_and_a_lower_goal_fulfils_it()
    {
        // The first sighting of the batch is before the creation of the request.
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        var request = (await SetAsync("RifleC", 3, null)).Request;
        await UploadAsAsync(FactoryBatches(before, (0, 3600, Crates(Rifle, 9))));
        await UploadAsAsync(Bravo, "bravo", FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))));

        var lower = await SetAsync("RifleC", 1, null);
        var next = await SetAsync("RifleC", 2, null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lower.Change, Is.EqualTo(RequestChange.Fulfilled));
            Assert.That(lower.Request.RequestId, Is.EqualTo(request.RequestId));
            Assert.That(
                lower.Request.Contributors,
                Is.EqualTo(new RequestContributor[] { new(Bravo, 1) })
            );
            Assert.That(lower.Request.ClosedBy, Is.EqualTo(Alpha));
            // The next request of the item is a new request.
            Assert.That(next.Change, Is.EqualTo(RequestChange.Created));
            Assert.That(next.Request.RequestId, Is.Not.EqualTo(request.RequestId));
            Assert.That(
                (await RequestsAsync(r => r.ListAsync(Guild, null, null, default)))!.Select(r =>
                    r.State
                ),
                Is.EqualTo(new[] { RequestState.Open, RequestState.Fulfilled })
            );
        }
    }

    [Test]
    public async Task Cancel_closes_an_open_request_only()
    {
        var request = (await SetAsync("TruckC", 2, null)).Request;

        var cancelled = await RequestsAsync(r =>
            r.CancelAsync(Guild, request.RequestId, Actor, default)
        );
        var again = await RequestsAsync(r =>
            r.CancelAsync(Guild, request.RequestId, Actor, default)
        );
        var unknown = await RequestsAsync(r =>
            r.CancelAsync(Guild, Guid.NewGuid(), Actor, default)
        );
        // A cancelled request counts no queue.
        await UploadAsAsync(FactoryBatches(_seen, (5, 600, Crates(Truck, 5))));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled.Value!.Change, Is.EqualTo(RequestChange.Cancelled));
            Assert.That(cancelled.Value.Request.ClosedBy, Is.EqualTo(Alpha));
            Assert.That(again.Refusal, Is.EqualTo("The MPF order is cancelled."));
            Assert.That(unknown.Refusal, Is.EqualTo("The guild has no MPF order with this ID."));
            Assert.That((await FindAsync(request.RequestId)).Done, Is.Zero);
        }
    }

    [Test]
    public async Task An_indefinite_request_counts_without_a_goal_until_a_member_closes_it()
    {
        var created = await SetAsync("RifleC", null, null);
        // No upper limit: a large goal, then no goal again.
        var large = await SetAsync("RifleC", 1000, null);
        var indefinite = await SetAsync("RifleC", null, 2);
        await UploadAsAsync(
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))),
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))) with
            {
                X = 0.5f,
            }
        );
        var counted = await FindAsync(created.Request.RequestId);

        var closed = await RequestsAsync(r =>
            r.CloseAsync(Guild, created.Request.RequestId, Actor, default)
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(created.Request.Queues, Is.Null);
            Assert.That(large.Request.Queues, Is.EqualTo(1000));
            Assert.That(indefinite.Change, Is.EqualTo(RequestChange.Updated));
            Assert.That(indefinite.Request.Queues, Is.Null);
            Assert.That(indefinite.Request.Rank, Is.EqualTo(2));
            Assert.That(counted.State, Is.EqualTo(RequestState.Open));
            Assert.That(counted.Done, Is.EqualTo(2));
            Assert.That(counted.Progress, Is.EqualTo("2 queues"));
            Assert.That(closed.Value!.Change, Is.EqualTo(RequestChange.Fulfilled));
            Assert.That(closed.Value.Request.State, Is.EqualTo(RequestState.Fulfilled));
            Assert.That(closed.Value.Request.Queues, Is.EqualTo(2));
            Assert.That(closed.Value.Request.Progress, Is.EqualTo("2/2 queues"));
            Assert.That(closed.Value.Request.ClosedBy, Is.EqualTo(Alpha));
        }
    }

    [Test]
    public async Task Close_ends_a_finite_request_at_its_done_queues_and_needs_a_done_queue()
    {
        var empty = (await SetAsync("TruckC", null, null)).Request;
        var rifles = (await SetAsync("RifleC", 5, null)).Request;
        await UploadAsAsync(FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))));

        var refused = await RequestsAsync(r =>
            r.CloseAsync(Guild, empty.RequestId, Actor, default)
        );
        var closed = await RequestsAsync(r =>
            r.CloseAsync(Guild, rifles.RequestId, Actor, default)
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                refused.Refusal,
                Is.EqualTo("The MPF order has no done queues. Cancel it instead.")
            );
            Assert.That((await FindAsync(empty.RequestId)).State, Is.EqualTo(RequestState.Open));
            Assert.That(closed.Value!.Request.Progress, Is.EqualTo("1/1 queues"));
            Assert.That(closed.Value.Request.State, Is.EqualTo(RequestState.Fulfilled));
        }
    }

    [Test]
    public async Task Each_counted_crate_is_a_point_on_the_request_board()
    {
        await SetAsync("RifleC", null, null);
        await SetAsync("TruckC", null, null);
        await UploadAsAsync(
            FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9)), (5, 600, Crates(Truck, 5)))
        );
        await UploadAsAsync(Bravo, "bravo", FactoryBatches(_seen, (5, 600, Crates(Truck, 5))));
        // An upload without a Discord user gives no points.
        await UploadAsAsync(null, "nobody", FactoryBatches(_seen, (0, 3600, Crates(Rifle, 9))));

        var all = await BoardAsync(null);
        var vehicles = await BoardAsync("Vehicles");
        await using var db = _factory.CreateDb();
        var points = await db
            .MemberPoints.Where(p => p.Board.StartsWith("requests"))
            .OrderBy(p => p.Board)
            .ThenBy(p => p.DiscordUserId)
            .Select(p => new { p.Board, p.Points })
            .ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                points,
                Is.EqualTo(
                    new[]
                    {
                        new { Board = "requests", Points = 14L },
                        new { Board = "requests", Points = 5L },
                        new { Board = "requests/Small Arms", Points = 9L },
                        new { Board = "requests/Vehicles", Points = 5L },
                        new { Board = "requests/Vehicles", Points = 5L },
                    }
                )
            );
            Assert.That(
                all.Rows.Select(r => (r.UserId, r.Points)),
                Is.EqualTo(new[] { (Alpha, 14L), (Bravo, 5L) })
            );
            Assert.That(vehicles.Rows.Select(r => r.Points), Is.EqualTo(new[] { 5L, 5L }));
        }
    }

    [Test]
    public async Task Unranked_requests_share_the_place_after_the_ranked_requests()
    {
        // The test catalog names TruckC "Test Truck" and has no name for GrenadeC.
        await SetAsync("TruckC", 1, null);
        await SetAsync("RifleC", 1, 2);
        await SetAsync("GrenadeC", 1, null);
        await SetAsync("FlatbedTruck", 1, 1);

        var open = await RequestsAsync(r => r.ListAsync(Guild, RequestState.Open, null, default));

        Assert.That(
            open!.Select(r => r.CodeName),
            Is.EqualTo(new[] { "FlatbedTruck", "RifleC", "GrenadeC", "TruckC" })
        );
    }

    [Test]
    public void Each_item_of_the_mass_production_factory_is_in_one_category()
    {
        var items = FactoryVersions.MassProductionVersion.Categories.SelectMany(c => c.Items);

        Assert.That(items, Is.Unique);
    }

    [TestCase("Small Arms", 9)]
    [TestCase("Vehicles", 5)]
    [TestCase("Structures", 5)]
    public void A_full_queue_has_the_crates_of_its_category(string category, int crates) =>
        Assert.That(ProductionRequests.QueueCrates(category), Is.EqualTo(crates));

    private async Task<RequestOutcome> SetAsync(string item, int? queues, int? rank)
    {
        var result = await RequestsAsync(r =>
            r.SetAsync(Guild, item, queues, rank, Actor, default)
        );
        Assert.That(result.Refusal, Is.Null);
        return result.Value!;
    }

    private async Task<RequestRecord> FindAsync(Guid requestId) =>
        (await RequestsAsync(r => r.FindAsync(Guild, requestId, default)))!;

    private async Task<Standings> BoardAsync(string? category)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope
            .ServiceProvider.GetRequiredService<Leaderboard>()
            .GetAsync(
                Guild,
                LeaderboardBoard.Requests,
                category,
                LeaderboardPeriod.War,
                null,
                default
            );
        return result.Standings!;
    }

    /// <summary>Calls the service in its own scope, as a tool call or a command does.</summary>
    private async Task<T> RequestsAsync<T>(Func<ProductionRequests, Task<T>> call)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<ProductionRequests>());
    }

    /// <summary>Uploads the pins as a member: the token subject and the Discord user.</summary>
    private async Task UploadAsAsync(ulong? discordId, string subject, params Pinned[] pins)
    {
        using var client = _factory.CreateAuthorizedClient(
            subject: subject,
            discordId: discordId?.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(MapDataWriter.File(pins)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private Task UploadAsAsync(params Pinned[] pins) => UploadAsAsync(Alpha, "alpha", pins);
}
