using System.Net;
using System.Text.Json;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Pins.Tech;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;

namespace Custos.Server.Tests.Pins;

/// <summary>The tech of the bunker bases. The events need Docker for the broker.</summary>
public sealed class TechWorkflowTests
{
    private const ulong Guild = 300000000000000001;
    private const ulong User = 400000000000000001;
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
    public async Task Find_structures_shows_the_items_with_their_names()
    {
        using var factory = Factory();
        await UploadAsync(factory, Base(T1, Built));

        var result = await FindStructuresAsync(factory);
        var tech = result.GetProperty("items")[0].GetProperty("details").GetProperty("bunker_tech");

        var items = tech.GetProperty("items").EnumerateArray().ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tech.GetProperty("version").GetString(), Is.EqualTo("fort_base.1"));
            Assert.That(items, Has.Count.EqualTo(11));
            Assert.That(items[10].GetProperty("name").GetString(), Is.EqualTo("Advanced Bunker"));
            Assert.That(items[10].GetProperty("progress").GetInt32(), Is.Zero);
            Assert.That(
                result.GetProperty("details_legend").GetProperty("bunker_tech").GetString(),
                Does.StartWith("items gives the progress")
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
        var items = (await FindStructuresAsync(factory))
            .GetProperty("items")[0]
            .GetProperty("details")
            .GetProperty("bunker_tech")
            .GetProperty("items");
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
        }

        await UploadAsync(factory, Base(T3.AddHours(1), Built));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);
    }

    private static CustosFactory Factory(string? events = null) =>
        new(
            discord: new FakeDiscordDirectory().Add(Guild, User, administrator: true),
            mcp: true,
            events: events
        );

    private static Pinned Base(DateTimeOffset seen, byte[] values) =>
        new("OriginHex", 0.25f, 0.75f, "FortBaseT2", seen, [], Values: values);

    private static PinnedItem Parse(Pinned pin) =>
        MapDataFile.Parse(MapDataWriter.File(pin)).Single();

    private static async Task UploadAsync(CustosFactory factory, Pinned pin)
    {
        using var client = factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: User.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(MapDataWriter.File(pin)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private static async Task<JsonElement> FindStructuresAsync(CustosFactory factory)
    {
        using var http = factory.CreateMcpClient(User.ToString());
        await using var client = await ConnectAsync(http);
        var result = await client.CallToolAsync(
            "find_structures",
            new Dictionary<string, object?> { ["guild_id"] = Guild.ToString() }
        );
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }
}
