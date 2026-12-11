using System.Net;
using System.Text.Json;
using Custos.Server.Discord;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;

namespace Custos.Server.Tests.Mcp;

/// <summary>The tool of the leaderboards (issues #152 and #289).</summary>
public sealed class LeaderboardToolTests
{
    private const ulong Guild = 300000000000000001;
    private const ulong Uploader = 400000000000000001;
    private const ulong Member = 400000000000000002;
    private const ulong ReadRole = 100000000000000002;

    private CustosFactory _factory = null!;

    [SetUp]
    public async Task SetUp()
    {
        var discord = new FakeDiscordDirectory()
            .Add(Guild, Uploader, roleIds: ReadRole)
            .Add(Guild, Member, roleIds: ReadRole);
        _factory = new CustosFactory(discord: discord, mcp: true);
        await SaveSettingsAsync(leaderboard: true);

        using var client = _factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: Uploader.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(SaveFile));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Member_reads_the_board_of_the_war_and_of_all_time()
    {
        await using var db = _factory.CreateDb();
        var points = await db.Uploads.Select(u => u.StockpilesRefreshed).SingleAsync();

        var war = Json(await CallAsync(Member, new()));
        var all = Json(await CallAsync(Member, new() { ["period"] = "all" }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(points, Is.GreaterThan(0));
            Assert.That(war.GetProperty("period").GetString(), Is.EqualTo("war"));
            Assert.That(war.GetProperty("war").GetInt32(), Is.EqualTo(142));
            Assert.That(war.GetProperty("total").GetInt32(), Is.EqualTo(1));
            var row = war.GetProperty("items")[0];
            Assert.That(row.GetProperty("rank").GetInt32(), Is.EqualTo(1));
            Assert.That(row.GetProperty("user_id").GetString(), Is.EqualTo($"{Uploader}"));
            Assert.That(row.GetProperty("user_name").GetString(), Is.EqualTo($"Member {Uploader}"));
            Assert.That(row.GetProperty("points").GetInt64(), Is.EqualTo(points));
            Assert.That(row.GetProperty("total_points").GetInt64(), Is.EqualTo(points));
            Assert.That(all.GetProperty("period").GetString(), Is.EqualTo("all"));
            Assert.That(
                all.TryGetProperty("war", out var allWar) ? allWar.ValueKind : default,
                Is.AnyOf(JsonValueKind.Null, JsonValueKind.Undefined)
            );
            Assert.That(all.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Unknown_period_and_a_board_that_is_off_are_refused()
    {
        var unknown = await CallAsync(Member, new() { ["period"] = "month" });
        await SaveSettingsAsync(leaderboard: false);
        var off = await CallAsync(Member, new());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unknown.IsError, Is.True);
            Assert.That(Text(unknown), Does.Contain("period must be war, week, or all"));
            Assert.That(off.IsError, Is.True);
            Assert.That(Text(off), Does.Contain("The leaderboard is off"));
        }
    }

    [Test]
    public async Task Production_board_takes_a_category_in_any_case()
    {
        var board = Json(
            await CallAsync(Member, new() { ["board"] = "production", ["category"] = "small arms" })
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(board.GetProperty("board").GetString(), Is.EqualTo("production"));
            Assert.That(board.GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            // The upload of the set-up has no factory batches.
            Assert.That(board.GetProperty("total").GetInt32(), Is.Zero);
        }
    }

    [Test]
    public async Task Unknown_board_and_a_wrong_category_are_refused()
    {
        var board = await CallAsync(Member, new() { ["board"] = "stockpiles" });
        var uploads = await CallAsync(Member, new() { ["category"] = "Vehicles" });
        var unknown = await CallAsync(
            Member,
            new() { ["board"] = "production", ["category"] = "Boats" }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                Text(board),
                Does.Contain("board must be uploads, production, or requests")
            );
            Assert.That(
                Text(uploads),
                Does.Contain("category needs the board production or requests")
            );
            Assert.That(Text(unknown), Does.Contain("category must be one of: Small Arms"));
        }
    }

    private async Task SaveSettingsAsync(bool leaderboard)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .SaveAsync(
                Guild,
                GuildSettings.Default with
                {
                    Access = new AccessSettings { ReadRoleIds = [ReadRole] },
                    Leaderboard = new LeaderboardSettings { Enabled = leaderboard },
                },
                Uploader,
                "test",
                default
            );
    }

    private static JsonElement Json(CallToolResult result)
    {
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    private async Task<CallToolResult> CallAsync(ulong user, Dictionary<string, object?> arguments)
    {
        arguments["guild_id"] = Guild.ToString();
        using var http = _factory.CreateMcpClient(user.ToString());
        await using var client = await ConnectAsync(http);
        return await client.CallToolAsync("get_leaderboard", arguments);
    }
}
