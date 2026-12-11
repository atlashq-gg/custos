using System.Net;
using System.Text.Json;
using Custos.Server.Discord;
using Custos.Server.Mcp;
using Custos.Server.Pins.Factories;
using Custos.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Mcp;

/// <summary>The tools of the production requests (issue #290).</summary>
public sealed class RequestToolTests
{
    private const ulong Officer = 400000000000000001;
    private const ulong Member = 400000000000000002;
    private const ulong ReadRole = 100000000000000002;
    private const ulong TargetRole = 100000000000000004;

    private static readonly byte Rifle = (byte)
        FactoryVersions.MassProductionVersion.Categories[0].Items.ToList().IndexOf("RifleC");

    private CustosFactory _factory = null!;

    [SetUp]
    public async Task SetUp()
    {
        var discord = new FakeDiscordDirectory()
            .Add(Guild, Officer, roleIds: [ReadRole, TargetRole])
            .Add(Guild, Member, roleIds: ReadRole);
        _factory = new CustosFactory(discord: discord, mcp: true);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<GuildSettingsStore>()
                .SaveAsync(
                    Guild,
                    GuildSettings.Default with
                    {
                        Access = new AccessSettings
                        {
                            ReadRoleIds = [ReadRole],
                            TargetRoleIds = [TargetRole],
                        },
                    },
                    Officer,
                    "test",
                    default
                );
        }

        // The first upload records the war.
        await UploadAsync(FactoryBatches(FakeWarApi.War142.StartedAt!.Value.AddDays(1)));
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Officer_sets_a_request_and_a_member_reads_who_fulfilled_its_queues()
    {
        var set = Json(
            await CallAsync(
                Officer,
                "set_request",
                new()
                {
                    ["item"] = "Test Rifle",
                    ["queues"] = 2,
                    ["rank"] = 1,
                }
            )
        );
        await UploadAsync(
            FactoryBatches(DateTimeOffset.UtcNow.AddMinutes(1), (0, 3600, Crates(Rifle, 9)))
        );

        var open = Json(await CallAsync(Member, "get_requests", new()));
        var officer = Json(
            await CallAsync(
                Member,
                "get_requests",
                new() { ["member"] = $"{Officer}", ["state"] = "all" }
            )
        );
        var member = Json(
            await CallAsync(Member, "get_requests", new() { ["member"] = $"{Member}" })
        );

        var request = open.GetProperty("items").EnumerateArray().Single();
        var contributor = request.GetProperty("contributors").EnumerateArray().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(set.GetProperty("change").GetString(), Is.EqualTo("created"));
            Assert.That(open.GetProperty("war").GetInt32(), Is.EqualTo(142));
            Assert.That(open.GetProperty("state").GetString(), Is.EqualTo("open"));
            Assert.That(
                request.GetProperty("request_id").GetString(),
                Is.EqualTo(set.GetProperty("request_id").GetString())
            );
            Assert.That(
                request.GetProperty("item").GetProperty("code_name").GetString(),
                Is.EqualTo("RifleC")
            );
            Assert.That(request.GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(request.GetProperty("queues").GetInt32(), Is.EqualTo(2));
            Assert.That(request.GetProperty("queue_crates").GetInt32(), Is.EqualTo(9));
            Assert.That(request.GetProperty("done").GetInt32(), Is.EqualTo(1));
            Assert.That(request.GetProperty("rank").GetInt32(), Is.EqualTo(1));
            Assert.That(
                request.GetProperty("created_by_name").GetString(),
                Is.EqualTo($"Member {Officer}")
            );
            Assert.That(request.TryGetProperty("change", out _), Is.False);
            Assert.That(contributor.GetProperty("user_id").GetString(), Is.EqualTo($"{Officer}"));
            Assert.That(
                contributor.GetProperty("user_name").GetString(),
                Is.EqualTo($"Member {Officer}")
            );
            Assert.That(contributor.GetProperty("queues").GetInt32(), Is.EqualTo(1));
            Assert.That(officer.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
            Assert.That(member.GetProperty("items").GetArrayLength(), Is.Zero);
        }
    }

    [Test]
    public async Task Member_without_targets_is_refused()
    {
        var set = await CallAsync(
            Member,
            "set_request",
            new() { ["item"] = "RifleC", ["queues"] = 1 }
        );
        var cancel = await CallAsync(
            Member,
            "cancel_request",
            new() { ["request_id"] = $"{Guid.NewGuid()}", ["confirm"] = true }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(set), Does.Contain(McpProblem.ForbiddenType));
            Assert.That(Text(cancel), Does.Contain(McpProblem.ForbiddenType));
        }
    }

    [Test]
    public async Task Cancel_needs_confirm_and_closes_the_request()
    {
        var set = Json(
            await CallAsync(Officer, "set_request", new() { ["item"] = "TruckC", ["queues"] = 3 })
        );
        var arguments = new Dictionary<string, object?>
        {
            ["request_id"] = set.GetProperty("request_id").GetString(),
        };

        var refused = await CallAsync(Officer, "cancel_request", arguments);
        arguments["confirm"] = true;
        var cancelled = Json(await CallAsync(Officer, "cancel_request", arguments));
        var open = Json(await CallAsync(Member, "get_requests", new()));
        var closed = Json(
            await CallAsync(Member, "get_requests", new() { ["state"] = "cancelled" })
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(refused), Does.Contain("needs confirm"));
            Assert.That(cancelled.GetProperty("change").GetString(), Is.EqualTo("cancelled"));
            Assert.That(cancelled.GetProperty("state").GetString(), Is.EqualTo("cancelled"));
            Assert.That(cancelled.GetProperty("closed_by").GetString(), Is.EqualTo($"{Officer}"));
            Assert.That(open.GetProperty("items").GetArrayLength(), Is.Zero);
            Assert.That(closed.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task An_indefinite_request_counts_until_close_with_confirm()
    {
        var set = Json(await CallAsync(Officer, "set_request", new() { ["item"] = "RifleC" }));
        await UploadAsync(
            FactoryBatches(DateTimeOffset.UtcNow.AddMinutes(1), (0, 3600, Crates(Rifle, 9)))
        );
        var arguments = new Dictionary<string, object?>
        {
            ["request_id"] = set.GetProperty("request_id").GetString(),
        };

        var refused = await CallAsync(Officer, "close_request", arguments);
        arguments["confirm"] = true;
        var closed = Json(await CallAsync(Officer, "close_request", arguments));

        using (Assert.EnterMultipleScope())
        {
            // A null member is absent: an indefinite request has no queues.
            Assert.That(set.TryGetProperty("queues", out _), Is.False);
            Assert.That(Text(refused), Does.Contain("needs confirm"));
            Assert.That(closed.GetProperty("change").GetString(), Is.EqualTo("fulfilled"));
            Assert.That(closed.GetProperty("state").GetString(), Is.EqualTo("fulfilled"));
            Assert.That(closed.GetProperty("queues").GetInt32(), Is.EqualTo(1));
            // The close sets the goal, and the request stays indefinite.
            Assert.That(set.GetProperty("indefinite").GetBoolean(), Is.True);
            Assert.That(closed.GetProperty("indefinite").GetBoolean(), Is.True);
            Assert.That(closed.GetProperty("done").GetInt32(), Is.EqualTo(1));
        }
    }

    [TestCase("get_requests", "state", "closed", "state must be open")]
    [TestCase("get_requests", "member", "Alpha", "member must be a Discord user ID")]
    [TestCase("set_request", "item", "Rifle", "matches more than one item")]
    [TestCase("cancel_request", "request_id", "abc", "no MPF order with this ID")]
    public async Task Wrong_arguments_are_refused(
        string tool,
        string name,
        string value,
        string message
    )
    {
        var arguments = new Dictionary<string, object?> { [name] = value };
        if (tool == "set_request")
            arguments["queues"] = 1;

        var result = await CallAsync(Officer, tool, arguments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain(message));
        }
    }

    private async Task UploadAsync(Pinned pin)
    {
        using var client = _factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: Officer.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(MapDataWriter.File(pin)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private static JsonElement Json(CallToolResult result)
    {
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    private async Task<CallToolResult> CallAsync(
        ulong user,
        string tool,
        Dictionary<string, object?> arguments
    )
    {
        arguments["guild_id"] = Guild.ToString();
        using var http = _factory.CreateMcpClient(user.ToString());
        await using var client = await ConnectAsync(http);
        return await client.CallToolAsync(tool, arguments);
    }
}
