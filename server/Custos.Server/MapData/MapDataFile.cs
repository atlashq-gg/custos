using System.Text.Json.Nodes;

namespace Custos.Server.MapData;

/// <summary>
/// A map item that the player pinned. The file holds no ID for it. The parser reads only the
/// identity of the item. It gives the details as they are in the file, with all members, and the
/// pin workflows (<see cref="Pins.IPinWorkflow"/>) read them.
/// </summary>
/// <param name="Region">The map name, for example <c>OriginHex</c>. The war API uses the same
/// names.</param>
/// <param name="X">The normalized map coordinate. For a world structure it is equal to <c>x</c> of
/// the war API.</param>
/// <param name="Y">The normalized map coordinate. For a world structure it is equal to <c>y</c> of
/// the war API.</param>
/// <param name="CodeName">The structure type, for example <c>StorageFacility</c>.</param>
/// <param name="LastUpdated">The time of the data in this item.</param>
/// <param name="RenderState">The enum value of <c>RenderState</c>, when the item has one.</param>
/// <param name="Details">The recent item details (<c>RecentMapItemDetails</c>), or the initial
/// details when the item has no recent details.</param>
/// <param name="InitialDetails">The initial item details (<c>InitalMapItemDetails</c>), when the
/// item has them.</param>
public sealed record PinnedItem(
    string Region,
    float X,
    float Y,
    string CodeName,
    DateTimeOffset LastUpdated,
    string? RenderState,
    JsonObject Details,
    JsonObject? InitialDetails
);

/// <summary>The map data file of Foxhole (<c>&lt;steamid&gt;_MapData.sav</c>).</summary>
internal static class MapDataFile
{
    public const string SaveGameClass = "/Script/War.PlayerMapDataSaveGame";

    /// <exception cref="GvasFormatException">The data is not a map data file.</exception>
    public static IReadOnlyList<PinnedItem> Parse(ReadOnlyMemory<byte> data)
    {
        var file = GvasReader.Read(data);
        if (file.SaveGameClass != SaveGameClass)
            throw new GvasFormatException($"The save game is not {SaveGameClass}.");

        return
        [
            .. PinArrays
                .SelectMany(name => file.Properties[name] as JsonArray ?? [])
                .Select(item => PinnedItem(PinJson.Required<JsonObject>(item, "the pinned item"))),
        ];
    }

    /// <summary>The arrays of the pins, by faction: <c>C</c> in the file of a Colonial player, and
    /// <c>W</c> in the file of a Warden player.</summary>
    private static readonly string[] PinArrays = ["PinnedMapToolTipsC", "PinnedMapToolTipsW"];

    private static PinnedItem PinnedItem(JsonObject item)
    {
        var coordinates = PinJson.Required<JsonObject>(
            item["NormalizedMapCoords"],
            "NormalizedMapCoords"
        );
        // The game writes "Inital".
        var initial = item["InitalMapItemDetails"] as JsonObject;

        return new PinnedItem(
            Region: Region(PinJson.Value<string>(item, "MapId")),
            X: PinJson.Value<float>(coordinates, "x"),
            Y: PinJson.Value<float>(coordinates, "y"),
            CodeName: PinJson.Value<string>(item, "CodeName"),
            LastUpdated: PinJson.Value<DateTimeOffset>(item, "LastUpdated"),
            RenderState: item["RenderState"] is JsonValue state
            && state.TryGetValue<string>(out var value)
                ? value
                : null,
            Details: PinJson.Required<JsonObject>(
                item["RecentMapItemDetails"] ?? initial,
                "the item details"
            ),
            InitialDetails: initial
        );
    }

    /// <summary>The map name from the enum value, for example <c>OriginHex</c> from
    /// <c>EWorldConquestMapId::OriginHex</c>.</summary>
    private static string Region(string mapId)
    {
        var separator = mapId.LastIndexOf("::", StringComparison.Ordinal);
        return separator < 0 ? mapId : mapId[(separator + 2)..];
    }
}

/// <summary>Typed reads of the JSON of a map data file, for the parser and the pin
/// workflows.</summary>
internal static class PinJson
{
    /// <exception cref="GvasFormatException">The node is not a <typeparamref
    /// name="T"/>.</exception>
    public static T Required<T>(JsonNode? node, string what)
        where T : JsonNode =>
        node as T ?? throw new GvasFormatException($"The file has no valid {what}.");

    /// <exception cref="GvasFormatException">The member is absent or not a <typeparamref
    /// name="T"/>.</exception>
    public static T Value<T>(JsonObject parent, string name) =>
        parent[name] is JsonValue value
        && value.TryGetValue<T>(out var result)
        && result is not null
            ? result
            : throw new GvasFormatException($"The file has no valid {name}.");

    /// <summary>The bytes of the member <c>Values</c> of the details, or <c>null</c> when the
    /// member is absent or empty.</summary>
    /// <exception cref="GvasFormatException">An element is not a number.</exception>
    public static short[]? Values(JsonObject details) =>
        details["Values"] is JsonArray { Count: > 0 } values
            ?
            [
                .. values.Select(v =>
                    v is JsonValue value && value.TryGetValue<int>(out var number)
                        ? (short)number
                        : throw new GvasFormatException("The file has no valid Values.")
                ),
            ]
            : null;
}
