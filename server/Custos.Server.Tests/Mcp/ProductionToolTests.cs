using System.Text.Json;
using Custos.Server.MapData;
using Custos.Server.Pins.Factories;
using Custos.Server.Tests.Infrastructure;
using ModelContextProtocol.Protocol;
using static Custos.Server.Tests.Mcp.McpClients;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Mcp;

/// <summary>The tool of the production at the factories (issue #289).</summary>
public sealed class ProductionToolTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);

    private CustosFactory _factory = null!;

    /// <summary>Two orders that ended in the past, and an order of now that has not
    /// ended.</summary>
    [SetUp]
    public async Task SetUp()
    {
        _factory = Factory();
        await UploadAsync(_factory, Orders(T1, (0, 3600, Crates(7, 9)), (5, 600, Crates(26, 5))));
        await UploadAsync(_factory, Orders(DateTimeOffset.UtcNow, (0, 3600, Crates(8, 4))));
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Default_gives_the_finished_crates_of_each_item_in_the_war()
    {
        var result = Json(await CallAsync(new()));

        var rows = result.GetProperty("rows");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("war").GetInt32(), Is.EqualTo(142));
            Assert.That(result.GetProperty("stage").GetString(), Is.EqualTo("finished"));
            Assert.That(result.GetProperty("group_by").GetString(), Is.EqualTo("item"));
            Assert.That(
                result.GetProperty("from").GetDateTimeOffset(),
                Is.EqualTo(FakeWarApi.War142.StartedAt)
            );
            Assert.That(rows.GetArrayLength(), Is.EqualTo(2));
            Assert.That(rows[0].GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(
                rows[0].GetProperty("item").GetProperty("code_name").GetString(),
                Is.EqualTo("GrenadeC")
            );
            Assert.That(rows[0].GetProperty("crates").GetInt64(), Is.EqualTo(9));
            Assert.That(rows[0].GetProperty("orders").GetInt32(), Is.EqualTo(1));
            Assert.That(
                rows[1].GetProperty("item").GetProperty("code_name").GetString(),
                Is.EqualTo("FlatbedTruck")
            );
            // The order of now has not ended, so it does not count.
            Assert.That(result.GetProperty("crates").GetInt64(), Is.EqualTo(14));
            Assert.That(result.GetProperty("orders").GetInt32(), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Started_orders_by_category_count_the_order_of_now()
    {
        var result = Json(
            await CallAsync(new() { ["stage"] = "started", ["group_by"] = "category" })
        );

        var rows = result.GetProperty("rows");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rows.GetArrayLength(), Is.EqualTo(2));
            Assert.That(rows[0].GetProperty("category").GetString(), Is.EqualTo("Small Arms"));
            Assert.That(rows[0].GetProperty("crates").GetInt64(), Is.EqualTo(13));
            Assert.That(rows[0].GetProperty("orders").GetInt32(), Is.EqualTo(2));
            Assert.That(rows[0].TryGetProperty("item", out _), Is.False);
            Assert.That(rows[1].GetProperty("category").GetString(), Is.EqualTo("Vehicles"));
            Assert.That(result.GetProperty("crates").GetInt64(), Is.EqualTo(18));
            Assert.That(result.GetProperty("orders").GetInt32(), Is.EqualTo(3));
        }
    }

    [Test]
    public async Task Member_rows_name_the_user_and_items_give_the_matched_code_names()
    {
        var result = Json(
            await CallAsync(
                new()
                {
                    ["stage"] = "started",
                    ["group_by"] = "member",
                    ["items"] = new[] { "grenade" },
                }
            )
        );

        var row = result.GetProperty("rows").EnumerateArray().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                result
                    .GetProperty("matched_items")
                    .GetProperty("grenade")
                    .EnumerateArray()
                    .Select(e => e.GetString()),
                Is.EqualTo(new[] { "GrenadeC", "GrenadeW" })
            );
            Assert.That(row.GetProperty("user_id").GetString(), Is.EqualTo($"{User}"));
            Assert.That(row.GetProperty("user_name").GetString(), Is.EqualTo($"Member {User}"));
            Assert.That(row.GetProperty("crates").GetInt64(), Is.EqualTo(13));
            Assert.That(row.GetProperty("orders").GetInt32(), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Period_and_categories_narrow_the_orders()
    {
        var result = Json(
            await CallAsync(
                new()
                {
                    ["categories"] = new[] { "vehicles" },
                    ["to"] = T1.AddMinutes(30).ToString("O"),
                }
            )
        );
        var late = Json(await CallAsync(new() { ["from"] = T1.AddMinutes(30).ToString("O") }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                result.GetProperty("categories").EnumerateArray().Select(e => e.GetString()),
                Is.EqualTo(new[] { "Vehicles" })
            );
            Assert.That(
                result
                    .GetProperty("rows")
                    .EnumerateArray()
                    .Single()
                    .GetProperty("crates")
                    .GetInt64(),
                Is.EqualTo(5)
            );
            Assert.That(
                result.GetProperty("to").GetDateTimeOffset(),
                Is.EqualTo(T1.AddMinutes(30))
            );
            // The vehicles ended 10 minutes after the sighting, the grenades after one hour.
            Assert.That(late.GetProperty("crates").GetInt64(), Is.EqualTo(9));
        }
    }

    [TestCase("stage", "done", "stage must be finished or started")]
    [TestCase("group_by", "war", "group_by must be item, category, or member")]
    [TestCase("from", "yesterday", "from must be an ISO 8601 time")]
    public async Task Wrong_arguments_are_refused(string name, string value, string message)
    {
        var result = await CallAsync(new() { [name] = value });

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain(message));
    }

    [Test]
    public async Task Unknown_category_and_a_reversed_period_are_refused()
    {
        var category = await CallAsync(new() { ["categories"] = new[] { "Boats" } });
        var period = await CallAsync(
            new() { ["from"] = T1.ToString("O"), ["to"] = T1.AddHours(-1).ToString("O") }
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(category), Does.Contain("each category must be one of: Small Arms"));
            Assert.That(Text(period), Does.Contain("from must not be after to"));
        }
    }

    private static JsonElement Json(CallToolResult result)
    {
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }

    private async Task<CallToolResult> CallAsync(Dictionary<string, object?> arguments)
    {
        arguments["guild_id"] = Guild.ToString();
        using var http = _factory.CreateMcpClient(User.ToString());
        await using var client = await ConnectAsync(http);
        return await client.CallToolAsync("get_production", arguments);
    }

    /// <summary>A Mass Production Factory with the orders of the player.</summary>
    private static Pinned Orders(
        DateTimeOffset seen,
        params (byte Category, ushort Duration, byte[] Items)[] entries
    ) =>
        new(
            "OriginHex",
            0.25f,
            0.75f,
            FactoryWorkflow.MassProduction,
            seen,
            [],
            Values: [1, 0, 0, 0, 0, 0, 0]
        )
        {
            FactoryEntries = entries,
        };

    private static byte[] Crates(byte item, int count) => [.. Enumerable.Repeat(item, count)];
}
