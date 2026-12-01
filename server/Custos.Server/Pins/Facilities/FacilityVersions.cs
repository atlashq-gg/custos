namespace Custos.Server.Pins.Facilities;

/// <summary>An item that a facility builds, with its build time in seconds.</summary>
internal sealed record FacilityItem(string CodeName, int Seconds);

/// <summary>A modification of a facility, with the items that it adds after the items of the
/// facility.</summary>
internal sealed record FacilityModification(string Name, IReadOnlyList<FacilityItem> Items);

/// <summary>One version of the items of a facility (<see cref="IPinVersion"/>).</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Items">The items of the facility, in the order of the item IDs.</param>
/// <param name="Modifications">The known modifications, by the value of <c>DetailValue</c>.</param>
internal sealed record FacilityVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<FacilityItem> Items,
    IReadOnlyDictionary<short, FacilityModification> Modifications
) : IPinVersion
{
    /// <summary>
    /// The item of an ID. An ID after the items of the facility is an item of the installed
    /// modification: the ID minus the count of the items of the facility is its position there.
    /// <c>null</c> for an ID or a modification that the version does not know.
    /// </summary>
    public FacilityItem? Item(short modification, int id)
    {
        if (id < Items.Count)
            return Items[id];
        return
            Modifications.TryGetValue(modification, out var added)
            && id - Items.Count < added.Items.Count
            ? added.Items[id - Items.Count]
            : null;
    }
}

/// <summary>
/// The known versions of the production facilities. The items come from <c>AssemblyItems</c> of
/// <c>War/Content/Blueprints/Structures/Facilities/BPFacilityVehicleFactory*</c>, and the items of
/// a modification from <c>Modifications</c> there. The value of <c>DetailValue</c> for a
/// modification comes from the samples of issue #199.
/// </summary>
internal static class FacilityVersions
{
    public static readonly IReadOnlyList<FacilityVersion> All =
    [
        new(
            "small_assembly.1",
            new HashSet<string>(StringComparer.Ordinal) { "FacilityVehicleFactory1" },
            0,
            [
                new("MaterialPlatform", 15),
                new("MotorcycleOffensiveC", 180),
                new("TruckMobilityC", 300),
                new("TruckOffensiveC", 300),
                new("TruckDefensiveW", 300),
                new("TruckMobilityW", 300),
                new("SmallTrainEngine", 900),
                new("SmallTrainResource", 300),
                new("SmallTrainMaterial", 300),
                new("AmbulanceFlameC", 300),
                new("AmbulanceFlameW", 300),
                new("SmallTrainLiquid", 300),
                new("SmallTrainShipping", 300),
            ],
            new Dictionary<short, FacilityModification>
            {
                [59] = new(
                    "Naval Works",
                    [new("ShipPart1", 1500), new("ShipPart2", 300), new("ShipPart3", 43200)]
                ),
            }
        ),
        new(
            "large_assembly.1",
            new HashSet<string>(StringComparer.Ordinal) { "FacilityVehicleFactory2" },
            0,
            [
                new("TrainEngine", 21600),
                new("TrainCoal", 1800),
                new("TrainInfantry", 1800),
                new("TrainFlatbed", 1800),
                new("TrainCaboose", 1800),
            ],
            new Dictionary<short, FacilityModification>()
        ),
        new(
            "dry_dock.1",
            new HashSet<string>(StringComparer.Ordinal) { "FacilityVehicleFactory3" },
            0,
            [
                new("LargeShipBaseShip", 14400),
                new("LargeShipResourceShip", 14400),
                new("LargeShipStorageShip", 28800),
                new("LargeShipDestroyerC", 21600),
                new("LargeShipSubmarineW", 21600),
                new("LargeShipBattleShipC", 36000),
                new("LargeShipBattleShipW", 36000),
                new("LargeShipBattleShipAircraftW", 36000),
                new("LargeShipDestroyerW", 21600),
                new("LargeShipSubmarineC", 21600),
                new("LargeShipAircraftC", 36000),
                new("LargeShipLiquidShip", 14400),
            ],
            new Dictionary<short, FacilityModification>()
        ),
    ];

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static FacilityVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, or <c>null</c>.</summary>
    public static FacilityVersion? Select(string codeName, int war) =>
        PinVersions.Select(All, codeName, war);
}
