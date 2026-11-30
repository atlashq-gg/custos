using System.Net;
using System.Text.Json;
using Custos.Server.MapData;
using Custos.Server.Mcp;
using Custos.Server.Pins;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;

namespace Custos.Server.Tests.Pins;

/// <summary>A workflow that the test adds, as a new workflow would be added: it needs no change of
/// the upload pipeline or of the search tools.</summary>
public sealed class PinWorkflowTests
{
    private const ulong Guild = 300000000000000001;
    private const ulong User = 400000000000000001;
    private const string Tunnel = "MaintenanceTunnel";
    private static readonly DateTimeOffset Seen = FakeWarApi.War142.StartedAt!.Value.AddDays(1);

    private Recorder _recorder = null!;
    private CustosFactory _factory = null!;

    [SetUp]
    public void SetUp()
    {
        _recorder = new Recorder();
        _factory = new CustosFactory(
            discord: new FakeDiscordDirectory().Add(Guild, User, administrator: true),
            mcp: true,
            moreServices: services =>
            {
                services.AddSingleton(_recorder);
                services.AddPinWorkflow<FakeWorkflow>();
            }
        );
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Workflow_gets_only_the_pins_of_its_code_names_and_publishes_after_the_commit()
    {
        await UploadAsync(Pin("StorageFacility", 0.25f), Pin(Tunnel, 0.5f));

        await using var db = _factory.CreateDb();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(_recorder.Read, Is.EqualTo(new[] { Tunnel }));
            Assert.That(
                _recorder.Steps,
                Is.EqualTo(new[] { "begin", "observe 128", "publish after the commit" })
            );
            Assert.That(await db.Structures.CountAsync(), Is.EqualTo(2));
            // The stockpile workflow reads all pins, the tunnel too.
            Assert.That(await db.Stockpiles.CountAsync(), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_section_of_the_workflow()
    {
        await UploadAsync(Pin("StorageFacility", 0.25f), Pin(Tunnel, 0.5f));

        var result = await FindStructuresAsync();
        var rows = result.GetProperty("items").EnumerateArray().ToList();

        var tunnel = rows.Single(r => r.GetProperty("code_name").GetString() == Tunnel);
        var depot = rows.Single(r => r.GetProperty("code_name").GetString() != Tunnel);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                tunnel.GetProperty("details").GetProperty("fake").GetProperty("flags").GetString(),
                Is.EqualTo("128")
            );
            Assert.That(depot.TryGetProperty("details", out _), Is.False);
            Assert.That(
                result.GetProperty("details_legend").GetProperty("fake").GetString(),
                Is.EqualTo("flags is a number.")
            );
        }
    }

    [Test]
    public void Card_names_each_section_with_its_summary_when_it_has_one()
    {
        var card = McpSetup.CardWith(
            new Dictionary<string, PinSection>
            {
                ["bunker_tech"] = new("legend"),
                ["fake"] = new("legend", "the flags of the tunnels"),
            }
        );

        Assert.That(
            card,
            Does.EndWith(" in details: bunker_tech, fake (the flags of the tunnels).")
        );
    }

    private static Pinned Pin(string codeName, float x) =>
        new("OriginHex", x, 0.75f, codeName, Seen, [("Items", "Water", 5)]);

    private async Task UploadAsync(params Pinned[] items)
    {
        using var client = _factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: User.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(MapDataWriter.File(items)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private async Task<JsonElement> FindStructuresAsync()
    {
        using var http = _factory.CreateMcpClient(User.ToString());
        await using var client = await ConnectAsync(http);
        var result = await client.CallToolAsync(
            "find_structures",
            new Dictionary<string, object?> { ["guild_id"] = Guild.ToString() }
        );
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    internal sealed class Recorder
    {
        public List<string> Read { get; } = [];
        public List<string> Steps { get; } = [];
        public HashSet<Guid> Structures { get; } = [];
    }

    /// <summary>Reads <c>Flags</c> of the tunnels, and shows it as its section.</summary>
    internal sealed class FakeWorkflow(CustosDbContext db, Recorder recorder) : PinWorkflow<string>
    {
        public override string Name => "fake";

        public override PinSection Section { get; } =
            new("flags is a number.", "the flags of the tunnels");

        public override IReadOnlySet<string> CodeNames { get; } = new HashSet<string> { Tunnel };

        public override string? Read(PinnedItem item)
        {
            recorder.Read.Add(item.CodeName);
            return item.Details["Flags"]?.ToJsonString();
        }

        public override Task BeginAsync(
            Upload upload,
            IReadOnlyCollection<Guid> structureIds,
            CancellationToken cancellationToken
        )
        {
            recorder.Steps.Add("begin");
            return Task.CompletedTask;
        }

        public override Task ObserveAsync(
            PinContext context,
            string content,
            CancellationToken cancellationToken
        )
        {
            recorder.Steps.Add($"observe {content}");
            recorder.Structures.Add(context.StructureId);
            return Task.CompletedTask;
        }

        public override Task PublishAsync(Upload upload, CancellationToken cancellationToken)
        {
            recorder.Steps.Add(
                db.Database.CurrentTransaction is null
                    ? "publish after the commit"
                    : "publish in the transaction"
            );
            return Task.CompletedTask;
        }

        public override Task<IReadOnlyDictionary<Guid, object>> SectionsAsync(
            Guid warId,
            IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, object>>(
                structures
                    .Where(s => recorder.Structures.Contains(s.StructureId))
                    .ToDictionary(s => s.StructureId, object (_) => new { Flags = "128" })
            );
    }
}
