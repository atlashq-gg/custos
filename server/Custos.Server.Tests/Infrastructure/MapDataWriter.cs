using System.Buffers.Binary;
using System.Text;

namespace Custos.Server.Tests.Infrastructure;

/// <summary>A pinned item for <see cref="MapDataWriter"/>.</summary>
/// <param name="Public">The entries of the public stockpile, by member, for example
/// <c>("ItemCrates", "RifleC", 20)</c>.</param>
/// <param name="Reserves">The reserve stockpiles and their entries.</param>
/// <param name="WithInitial">The item has <c>InitalMapItemDetails</c> too, with the same
/// members, and a <c>RenderState</c>.</param>
/// <param name="Values">The member <c>Values</c> of the details, for example the tech of a bunker
/// base.</param>
/// <param name="DetailValues">The members <c>DetailValue</c> and <c>AltDetailValue</c> of the
/// details, for example the filters and the range of a maintenance tunnel.</param>
/// <param name="Refinery">The orders and the outputs of a refinery.</param>
/// <param name="FactoryEntries">The batches of the player at a factory: the category, the seconds
/// left, and the item of each crate.</param>
internal sealed record Pinned(
    string Region,
    float X,
    float Y,
    string CodeName,
    DateTimeOffset LastUpdated,
    (string Member, string CodeName, short Quantity)[] Public,
    (string Name, (string Member, string CodeName, short Quantity)[] Entries)[]? Reserves = null,
    bool WithInitial = false,
    byte[]? Values = null,
    (short DetailValue, short AltDetailValue)? DetailValues = null,
    PinnedRefinery? Refinery = null,
    (byte Category, ushort Duration, byte[] Items)[]? FactoryEntries = null
);

/// <summary>The refinery members of a <see cref="Pinned"/>. A <c>null</c> squad ID is the
/// personal access level.</summary>
internal sealed record PinnedRefinery(
    int? SquadId,
    (int Index, int Source, int Refined, int Duration)[] Orders,
    (int? SquadId, int Index, int Refined)[] Storages
);

/// <summary>
/// Writes a map data file in the GVAS format of UE 4.24, with the members that the server reads.
/// The tests do not use a real file of a player: it holds the names of reserve stockpiles and squad
/// IDs.
/// </summary>
internal static class MapDataWriter
{
    private static readonly string[] Members =
    [
        "Items",
        "ItemCrates",
        "Vehicles",
        "VehicleCrates",
        "Structures",
        "StructureCrates",
    ];

    public static byte[] File(params Pinned[] items) => FileOf("PinnedMapToolTipsC", items);

    /// <summary>A map data file with the pins in <paramref name="array"/>, for example
    /// <c>PinnedMapToolTipsW</c> for the file of a Warden player.</summary>
    public static byte[] FileOf(string array, params Pinned[] items) =>
        File(
            "/Script/War.PlayerMapDataSaveGame",
            Properties(StructArray(array, "PinnedMapToolTipSaveData", [.. items.Select(Item)]))
        );

    public static byte[] File(string saveGameClass, byte[] properties) =>
        [
            .. "GVAS"u8,
            .. Int32(2),
            .. Int32(518),
            .. UInt16(4),
            .. UInt16(24),
            .. UInt16(3),
            .. Int32(0),
            .. String("++UE4+Release-4.24"),
            .. Int32(3),
            .. Int32(1),
            .. new byte[16],
            .. Int32(7),
            .. String(saveGameClass),
            .. properties,
            .. Int32(0),
        ];

    private static byte[] Item(Pinned item)
    {
        var details = Details(item);
        return Properties([
            Struct("NormalizedMapCoords", "Vector2D", [.. Single(item.X), .. Single(item.Y)]),
            Enum("MapId", "EWorldConquestMapId", $"EWorldConquestMapId::{item.Region}"),
            .. item.WithInitial
                ? new[]
                {
                    Struct("InitalMapItemDetails", "MapItemDetails", details),
                    Enum("RenderState", "EMapItemRenderState", "EMapItemRenderState::Visible"),
                }
                : [],
            Struct("RecentMapItemDetails", "MapItemDetails", details),
            Name("CodeName", item.CodeName),
            Struct("LastUpdated", "DateTime", Int64(item.LastUpdated.UtcTicks)),
        ]);
    }

    private static byte[] Details(Pinned item) =>
        Properties([
            Int("Flags", 128),
            Struct("StockpileInfo", "MapDetailStockpileInfo", StockpileInfo(item.Public)),
            StructArray(
                "ReserveStockpileInfoList",
                "ReserveStockpileMapDetailInfo",
                [
                    .. (item.Reserves ?? []).Select(r =>
                        Properties(
                            Str("StockpileName", r.Name),
                            Struct(
                                "StockpileInfo",
                                "MapDetailStockpileInfo",
                                StockpileInfo(r.Entries)
                            )
                        )
                    ),
                ]
            ),
            .. Refinery(item.Refinery),
            .. item.FactoryEntries is not { } entries
                ? []
                : new[]
                {
                    StructArray(
                        "FactoryEntries",
                        "MapDetailFactoryEntry",
                        [
                            .. entries.Select(e =>
                                Properties(
                                    Byte("QueueIndex", e.Category),
                                    UInt16("Duration", e.Duration),
                                    ByteArray("CodeNames", e.Items)
                                )
                            ),
                        ]
                    ),
                },
            .. item.Values is null ? [] : new[] { ByteArray("Values", item.Values) },
            .. item.DetailValues is not { } values
                ? []
                : new[]
                {
                    Int16("DetailValue", values.DetailValue),
                    Int16("AltDetailValue", values.AltDetailValue),
                },
        ]);

    private static byte[][] Refinery(PinnedRefinery? refinery) =>
        refinery is null
            ? [StructArray("RefineryStorages", "MapDetailRefineryStorage", [])]
            :
            [
                Struct(
                    "RefineryOrderAccessLevel",
                    "RefineryOrderAccessLevel",
                    AccessLevel(refinery.SquadId)
                ),
                StructArray(
                    "RefineryOrders",
                    "MapDetailRefineryOrder",
                    [
                        .. refinery.Orders.Select(o =>
                            Properties(
                                Int("Index", o.Index),
                                Int("Source", o.Source),
                                Int("Refined", o.Refined),
                                Int("Duration", o.Duration)
                            )
                        ),
                    ]
                ),
                StructArray(
                    "RefineryStorages",
                    "MapDetailRefineryStorage",
                    [
                        .. refinery.Storages.Select(s =>
                            Properties(
                                Struct(
                                    "AccessLevel",
                                    "RefineryOrderAccessLevel",
                                    AccessLevel(s.SquadId)
                                ),
                                Int("Index", s.Index),
                                Int("Refined", s.Refined)
                            )
                        ),
                    ]
                ),
            ];

    private static byte[] AccessLevel(int? squadId) =>
        Properties(
            Enum(
                "Level",
                "ERefineryOrderAccessLevel",
                squadId is null
                    ? "ERefineryOrderAccessLevel::Personal"
                    : "ERefineryOrderAccessLevel::Squad"
            ),
            Int("SquadId", squadId ?? 0)
        );

    private static byte[] StockpileInfo(
        (string Member, string CodeName, short Quantity)[] entries
    ) =>
        Properties([
            .. Members.Select(member =>
                StructArray(
                    member,
                    "StockpileEntry",
                    [
                        .. entries
                            .Where(e => e.Member == member)
                            .Select(e =>
                                Properties(
                                    Name("CodeName", e.CodeName),
                                    Int16("Quantity", e.Quantity)
                                )
                            ),
                    ]
                )
            ),
        ]);

    public static byte[] Properties(params byte[][] properties) =>
        [.. properties.SelectMany(p => p), .. String("None")];

    public static byte[] Struct(string name, string structName, byte[] body) =>
        Property(name, "StructProperty", [.. String(structName), .. new byte[16]], body);

    public static byte[] StructArray(string name, string structName, byte[][] elements)
    {
        var body = elements.SelectMany(e => e).ToArray();
        return Property(
            name,
            "ArrayProperty",
            String("StructProperty"),
            [
                .. Int32(elements.Length),
                .. String(name),
                .. String("StructProperty"),
                .. Int64(body.Length),
                .. String(structName),
                .. new byte[16],
                0,
                .. body,
            ]
        );
    }

    /// <summary>An array of raw bytes. The reader knows it from its size: 4 + the count.</summary>
    public static byte[] ByteArray(string name, byte[] values) =>
        Property(
            name,
            "ArrayProperty",
            String("ByteProperty"),
            [.. Int32(values.Length), .. values]
        );

    public static byte[] Int(string name, int value) =>
        Property(name, "IntProperty", [], Int32(value));

    public static byte[] Int16(string name, short value) =>
        Property(name, "Int16Property", [], BitConverter.GetBytes(value));

    /// <summary>A byte without an enum.</summary>
    public static byte[] Byte(string name, byte value) =>
        Property(name, "ByteProperty", String("None"), [value]);

    public static byte[] UInt16(string name, ushort value) =>
        Property(name, "UInt16Property", [], UInt16(value));

    public static byte[] Name(string name, string value) =>
        Property(name, "NameProperty", [], String(value));

    public static byte[] Str(string name, string value) =>
        Property(name, "StrProperty", [], String(value));

    public static byte[] Enum(string name, string enumName, string value) =>
        Property(name, "EnumProperty", String(enumName), String(value));

    /// <summary>A property tag and its body. The size counts the body only.</summary>
    public static byte[] Property(string name, string type, byte[] tag, byte[] body) =>
        [.. String(name), .. String(type), .. Int64(body.Length), .. tag, 0, .. body];

    /// <summary>An FString: Latin-1 when possible, else UTF-16 with a negative length.</summary>
    public static byte[] String(string value)
    {
        if (value.All(c => c < 128))
            return [.. Int32(value.Length + 1), .. Encoding.Latin1.GetBytes(value), 0];
        return [.. Int32(-(value.Length + 1)), .. Encoding.Unicode.GetBytes(value), 0, 0];
    }

    private static byte[] Int32(int value) => BitConverter.GetBytes(value);

    private static byte[] Int64(long value) => BitConverter.GetBytes(value);

    private static byte[] UInt16(ushort value) => BitConverter.GetBytes(value);

    private static byte[] Single(float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return bytes;
    }
}
