using System.Net;
using System.Text.Json;
using Custos.Server.Discord;
using Custos.Server.Mcp;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;

namespace Custos.Server.Tests.Mcp;

/// <summary>The tools of the stockpile targets and the target templates (issue #63).</summary>
public sealed class TargetToolTests
{
    private const ulong Guild = 300000000000000001;
    private const ulong Officer = 400000000000000001;
    private const ulong Member = 400000000000000002;
    private const ulong ReadRole = 100000000000000002;
    private const ulong TargetRole = 100000000000000004;

    private static readonly object RifleCrates = Entry("RifleC", true, minimum: 40);
    private static readonly object Trucks = Entry("TruckC", false, priority: 1);

    private CustosFactory _factory = null!;
    private string _stockpile = null!;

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

        using var client = _factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: Officer.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(SaveFile));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var db = _factory.CreateDb();
        _stockpile = (
            await db.Stockpiles.Where(s => s.Name == null).Select(s => s.StockpileId).SingleAsync()
        ).ToString();
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Officer_sets_the_targets_and_a_member_reads_them_with_the_history()
    {
        var set = await CallAsync(
            Officer,
            "set_stockpile_targets",
            new() { ["stockpile_id"] = _stockpile, ["entries"] = new[] { RifleCrates, Trucks } }
        );
        var read = await CallAsync(
            Member,
            "get_stockpile_targets",
            new() { ["stockpile_id"] = _stockpile }
        );
        var history = await CallAsync(
            Member,
            "list_target_history",
            new() { ["stockpile_id"] = _stockpile }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(set.IsError, Is.Not.True, Text(set));
            var entries = Json(read).GetProperty("entries").EnumerateArray().ToList();
            Assert.That(entries, Has.Count.EqualTo(2));
            Assert.That(
                entries[0].GetProperty("display_name").GetString(),
                Is.EqualTo("Test Rifle")
            );
            Assert.That(entries[0].GetProperty("crated").GetBoolean(), Is.True);
            Assert.That(entries[0].GetProperty("minimum").GetInt32(), Is.EqualTo(40));
            var change = Json(history).GetProperty("items")[0];
            Assert.That(change.GetProperty("action").GetString(), Is.EqualTo("set"));
            Assert.That(change.GetProperty("mode").GetString(), Is.EqualTo("merge"));
            Assert.That(change.GetProperty("origin").GetString(), Is.EqualTo("mcp"));
            Assert.That(change.GetProperty("user_id").GetString(), Is.EqualTo($"{Officer}"));
            Assert.That(
                change.GetProperty("user_name").GetString(),
                Is.EqualTo($"Member {Officer}")
            );
        }
    }

    [Test]
    public async Task Member_without_targets_is_refused()
    {
        var result = await CallAsync(
            Member,
            "set_stockpile_targets",
            new() { ["stockpile_id"] = _stockpile, ["entries"] = new[] { RifleCrates } }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain(McpProblem.ForbiddenType));
        }
    }

    [Test]
    public async Task Replace_needs_confirm()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["stockpile_id"] = _stockpile,
            ["entries"] = new[] { RifleCrates },
            ["mode"] = "replace",
        };

        var refused = await CallAsync(Officer, "set_stockpile_targets", arguments);
        arguments["confirm"] = true;
        var replaced = await CallAsync(Officer, "set_stockpile_targets", arguments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(refused), Does.Contain("needs confirm"));
            Assert.That(replaced.IsError, Is.Not.True, Text(replaced));
        }
    }

    [Test]
    public async Task Unknown_code_name_and_unknown_stockpile_are_refused()
    {
        var unknownItem = await CallAsync(
            Officer,
            "set_stockpile_targets",
            new()
            {
                ["stockpile_id"] = _stockpile,
                ["entries"] = new[] { Entry("Nothing", false, minimum: 1) },
            }
        );
        var unknownStockpile = await CallAsync(
            Officer,
            "set_stockpile_targets",
            new() { ["stockpile_id"] = $"{Guid.NewGuid()}", ["entries"] = new[] { Trucks } }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(unknownItem), Does.Contain("no code name \"Nothing\""));
            Assert.That(Text(unknownStockpile), Does.Contain(McpProblem.NotVisibleType));
        }
    }

    [Test]
    public async Task Template_is_made_applied_changed_and_deleted()
    {
        var made = Json(
            await CallAsync(
                Officer,
                "save_target_template",
                new() { ["name"] = "Depot", ["entries"] = new[] { RifleCrates } }
            )
        );
        var id = made.GetProperty("template_id").GetString();
        Assert.That(
            made.GetProperty("updated_by_name").GetString(),
            Is.EqualTo($"Member {Officer}")
        );
        var applied = await CallAsync(
            Officer,
            "apply_target_template",
            new() { ["stockpile_id"] = _stockpile, ["template_id"] = id }
        );
        var changed = Json(
            await CallAsync(
                Officer,
                "save_target_template",
                new()
                {
                    ["template_id"] = id,
                    ["name"] = "Front Depot",
                    ["entries"] = new[] { Trucks },
                }
            )
        );
        var listed = Json(await CallAsync(Member, "list_target_templates", new()));
        var unconfirmed = await CallAsync(
            Officer,
            "delete_target_template",
            new() { ["template_id"] = id }
        );
        var deleted = await CallAsync(
            Officer,
            "delete_target_template",
            new() { ["template_id"] = id, ["confirm"] = true }
        );
        var history = Json(
            await CallAsync(Member, "list_target_history", new() { ["template_id"] = id })
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Json(applied).GetProperty("entries").GetArrayLength(), Is.EqualTo(1));
            Assert.That(changed.GetProperty("name").GetString(), Is.EqualTo("Front Depot"));
            Assert.That(changed.GetProperty("entries").GetArrayLength(), Is.EqualTo(2));
            Assert.That(
                listed.GetProperty("items")[0].GetProperty("entry_count").GetInt32(),
                Is.EqualTo(2)
            );
            Assert.That(Text(unconfirmed), Does.Contain("needs confirm"));
            Assert.That(deleted.IsError, Is.Not.True, Text(deleted));
            Assert.That(
                history
                    .GetProperty("items")
                    .EnumerateArray()
                    .Select(c => c.GetProperty("action").GetString()),
                Is.EqualTo(new[] { "delete", "update", "rename", "create" })
            );
        }
    }

    [Test]
    public async Task Template_comes_from_the_targets_of_a_stockpile()
    {
        await CallAsync(
            Officer,
            "set_stockpile_targets",
            new() { ["stockpile_id"] = _stockpile, ["entries"] = new[] { RifleCrates, Trucks } }
        );

        var copy = await CallAsync(
            Officer,
            "save_target_template",
            new() { ["name"] = "Depot", ["from_stockpile_id"] = _stockpile }
        );
        var twoSources = await CallAsync(
            Officer,
            "save_target_template",
            new()
            {
                ["name"] = "Other",
                ["from_stockpile_id"] = _stockpile,
                ["entries"] = new[] { Trucks },
            }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Json(copy).GetProperty("entries").GetArrayLength(), Is.EqualTo(2));
            Assert.That(Text(twoSources), Does.Contain("needs one of entries"));
        }
    }

    private static object Entry(
        string codeName,
        bool crated,
        int? minimum = null,
        int? priority = null
    ) =>
        new Dictionary<string, object?>
        {
            ["code_name"] = codeName,
            ["crated"] = crated,
            ["minimum"] = minimum,
            ["priority"] = priority,
        };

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
