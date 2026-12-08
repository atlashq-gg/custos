using System.Net;
using System.Text.Json;
using Custos.Server.Events;
using Custos.Server.MapData;
using Custos.Server.Pins.Factories;
using Custos.Server.Tests.Infrastructure;
using static Custos.Server.Tests.Infrastructure.UploadRequests;
using static Custos.Server.Tests.Mcp.McpClients;

namespace Custos.Server.Tests.Pins;

/// <summary>Uploads and searches of one administrator of one guild, for the tests of a pin
/// workflow.</summary>
internal static class WorkflowUploads
{
    public const ulong Guild = 300000000000000001;
    public const ulong User = 400000000000000001;

    public static CustosFactory Factory(string? events = null) =>
        new(
            discord: new FakeDiscordDirectory().Add(Guild, User, administrator: true),
            mcp: true,
            events: events
        );

    /// <summary>A Mass Production Factory with the batches of the player (issue #289).</summary>
    public static Pinned FactoryBatches(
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

    /// <summary>The items of a batch: <paramref name="count"/> crates of one item.</summary>
    public static byte[] Crates(byte item, int count) => [.. Enumerable.Repeat(item, count)];

    public static PinnedItem Parse(Pinned pin) =>
        MapDataFile.Parse(MapDataWriter.File(pin)).Single();

    public static async Task UploadAsync(CustosFactory factory, Pinned pin)
    {
        using var client = factory.CreateAuthorizedClient(
            guild: Guild.ToString(),
            discordId: User.ToString()
        );
        using var response = await client.PostAsync(UploadPath, Body(MapDataWriter.File(pin)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>The section of the workflow on the first structure of the result, and the
    /// legend of the section.</summary>
    public static async Task<(JsonElement Section, string? Legend)> FindSectionAsync(
        CustosFactory factory,
        string workflow
    )
    {
        var root = await FindStructuresAsync(factory);
        return (
            root.GetProperty("items")[0].GetProperty("details").GetProperty(workflow),
            root.GetProperty("details_legend").GetProperty(workflow).GetString()
        );
    }

    /// <summary>The result of <c>find_structures</c> for the guild.</summary>
    public static async Task<JsonElement> FindStructuresAsync(CustosFactory factory)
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

    /// <summary>The body of the next event of the type. Other events come before it.</summary>
    public static async Task<JsonElement> NextAsync(Broker.StreamReader reader, string type)
    {
        for (var i = 0; i < 10; i++)
        {
            var received = await reader.NextAsync();
            if (received.Subject == EventPublisher.Subject($"{Guild}", type))
                return received.Body;
        }

        throw new AssertionException($"No event of the type {type}.");
    }
}
