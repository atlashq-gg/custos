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
/// modification comes from the samples of issue #199: the values follow the order of
/// <c>Modifications</c>, from 53 on the small station to 62 on the large station.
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
                // EFortModificationType::MotorPool. No sample: the value follows from the order
                // of the other values.
                [53] = new(
                    "Motor Pool",
                    [
                        new("ArmoredCarOffensiveC", 300),
                        new("ArmoredCarTwinC", 300),
                        new("TanketteOffensiveC", 300),
                        new("TanketteFlameC", 600),
                        new("ScoutVehicleUtilityC", 180),
                        new("ScoutVehicleOffensiveC", 180),
                        new("ArmoredCarATW", 300),
                        new("ArmoredCarMobilityW", 300),
                        new("ArmoredCarFlameW", 300),
                        new("ArmoredCar2LargeW", 300),
                        new("ScoutVehicleOffensiveW", 180),
                        new("ScoutVehicleUtilityW", 180),
                        new("FieldAT2C", 600),
                        new("FieldAT2W", 600),
                    ]
                ),
                // EFortModificationType::ArtilleryFactory.
                [54] = new(
                    "Battery Line",
                    [
                        new("TruckMultiC", 300),
                        new("EmplacedMultiC", 600),
                        new("HalftrackMultiW", 300),
                        new("HalftrackDefensiveC", 300),
                        new("HalftrackArtilleryC", 300),
                        new("HalftrackOffensiveW", 300),
                        new("ScoutTankMultiW", 600),
                        new("TanketteMultiC", 600),
                        new("HalftrackTwinW", 300),
                        new("LargeFieldMultiW", 600),
                        new("ArmoredCar2MultiW", 300),
                        new("EmplacedAAC", 600),
                        new("EmplacedAAW", 600),
                    ]
                ),
                // EFortModificationType::LightVehicleAssembly.
                [55] = new(
                    "Field Station",
                    [
                        new("Harvester", 900),
                        new("ConstructionUtility", 900),
                        new("LandingCraftOffensiveC", 300),
                        new("FieldCannonDamageC", 300),
                        new("ScoutTankOffensiveW", 300),
                        new("FieldATDamageW", 300),
                        new("HeavyTruckC", 600),
                        new("HeavyTruckW", 600),
                        new("Motorcycle2IntelC", 600),
                        new("Motorcycle2IntelW", 600),
                        new("FlatbedTruckConcrete", 300),
                    ]
                ),
                // EFortModificationType::TankAssembly.
                [56] = new(
                    "Tank Factory",
                    [
                        new("DestroyerTankFlameW", 420),
                        new("LightTankFlameC", 300),
                        new("LightTankOffensiveC", 300),
                        new("LightTankMobilityC", 300),
                        new("MediumTankOffensiveC", 420),
                        new("MediumTank2TwinC", 420),
                        new("EmplacedCannonLargeC", 600),
                        new("LightTankDefensiveW", 300),
                        new("LightTankArtilleryW", 300),
                        new("MediumTankSiegeW", 420),
                        new("MediumTank2MultiW", 420),
                        new("EmplacedATLargeW", 600),
                        new("MediumTank2RangeW", 420),
                        new("MortarTankC", 180),
                    ]
                ),
                // EFortModificationType::WeaponsPlatformAssembly.
                [57] = new(
                    "Weapons Platform",
                    [
                        new("MediumTankLargeC", 600),
                        new("MediumTank2IndirectW", 600),
                        new("MediumTankATW", 600),
                        new("LargeFieldATC", 420),
                        new("LargeFieldCannonW", 420),
                        new("LargeFieldMortarC", 420),
                    ]
                ),
                // EFortModificationType::RocketAssembly.
                [58] = new(
                    "Advanced Structure Manufactory",
                    [
                        new("RocketPartBottom", 86400),
                        new("RocketPartCenter", 86400),
                        new("RocketPartTop", 86400),
                        new("FortConstructionPart", 300),
                        new("FortStructurePart", 300),
                        new("FortLRArtilleryPart", 1500),
                        new("FortIntelCenterPart", 1500),
                        new("FortWeatherStationPart", 1500),
                        new("FortGarrisonStationPart", 1500),
                        new("FortLargeRadarPart", 1500),
                    ]
                ),
                // EFortModificationType::ShipAssembly.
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
            new Dictionary<short, FacilityModification>
            {
                // EFortModificationType::TrainAssembly.
                [60] = new(
                    "Train Assembly",
                    [
                        new("TrainCombatCarC", 1800),
                        new("TrainCombatCarW", 1800),
                        new("TrainHospital", 129600),
                        new("TrainLRArtillery", 259200),
                    ]
                ),
                // EFortModificationType::HeavyTankAssembly.
                [61] = new(
                    "Heavy Tank Assembly",
                    [
                        new("BattleTankC", 64800),
                        new("BattleTankW", 64800),
                        new("BattleTankATC", 86400),
                        new("BattleTankDefensiveW", 79200),
                        new("BattleTankHeavyArtilleryC", 86400),
                        new("BattleTankHeavyArtilleryW", 86400),
                        new("SuperTankC", 172800),
                        new("SuperTankW", 172800),
                        new("BattleTankAAC", 64800),
                        new("BattleTankAAW", 64800),
                    ]
                ),
                // EFortModificationType::AircraftAssembly.
                [62] = new(
                    "Aircraft Assembly",
                    [
                        new("AircraftFighterC", 3600),
                        new("AircraftFighterW", 3600),
                        new("AircraftWaterW", 3600),
                        new("AircraftDiveC", 3600),
                        new("AircraftTorpedoW", 3600),
                        new("AircraftParatrooperC", 7200),
                        new("AircraftParatrooperW", 7200),
                        new("AircraftBomberC", 14400),
                        new("AircraftBomberW", 14400),
                        new("AircraftFighter2C", 3600),
                        new("AircraftRocketW", 3600),
                        new("AircraftTorpedoC", 3600),
                    ]
                ),
            }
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
