namespace Custos.Server.Pins.Factories;

/// <summary>A production category (<c>EFactoryQueueType</c>): its name, and the code names of its
/// items. A batch names each crate by its position in <paramref name="Items"/>. <paramref
/// name="BatchSize"/> replaces the crates of a full batch of the version.</summary>
internal sealed record FactoryQueueType(
    string Name,
    IReadOnlyList<string> Items,
    int? BatchSize = null
);

/// <summary>One version of the production queues of a factory: the order of the categories in
/// <c>Values</c>, their items, and the size of each queue (<see cref="IPinVersion"/>).</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Categories">The categories, in the order of <c>Values</c>.</param>
/// <param name="QueueSize">The maximum count of batches in the queue of one category.</param>
/// <param name="BatchSize">The crates of a full batch, unless the category sets its own.</param>
internal sealed record FactoryVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<FactoryQueueType> Categories,
    int QueueSize,
    int BatchSize
) : IPinVersion
{
    /// <summary>The crates of a full batch in the category at <paramref name="index"/>.</summary>
    public int FullBatch(int index) => Categories[index].BatchSize ?? BatchSize;

    /// <summary>The name of a category. A category that the version does not know is
    /// <c>category N</c>.</summary>
    public static string CategoryName(FactoryVersion? version, int index) =>
        version is not null && index < version.Categories.Count
            ? version.Categories[index].Name
            : $"category {index + 1}";

    /// <summary>The code name of an item of a category, or <c>null</c> when the version does not
    /// know it.</summary>
    public static string? ItemCodeName(FactoryVersion? version, int category, int item) =>
        version is not null
        && category < version.Categories.Count
        && item < version.Categories[category].Items.Count
            ? version.Categories[category].Items[item]
            : null;
}

/// <summary>
/// The known versions of the factories. The categories and their items come from
/// <c>ProductionCategories</c> of <c>SpecializedFactoryComponent</c> in
/// <c>War/Content/Blueprints/Structures/BPFactory</c> and <c>BPMassProduction</c>, and the queue
/// size from <c>MaxQueueSize</c> there. The Mass Production Factory adds the vehicles and the
/// structures after its categories (<c>bAutoAddVehicleProductionCategory</c>,
/// <c>bAutoAddStructureProductionCategory</c>). The samples of issues #218 and #289 confirm the
/// order.
/// </summary>
internal static class FactoryVersions
{
    private static readonly FactoryQueueType SmallArms = new(
        "Small Arms",
        [
            "AssaultRifleHeavyC",
            "AssaultRifleHeavyW",
            "AssaultRifleW",
            "AssaultRifleAmmo",
            "AssaultRifleC",
            "MGC",
            "MGW",
            "GrenadeC",
            "GrenadeW",
            "PistolLightW",
            "PistolAmmo",
            "Revolver",
            "RifleHeavyW",
            "RevolverAmmo",
            "RifleAutomaticC",
            "RifleAutomaticW",
            "RifleC",
            "RifleHeavyC",
            "RifleLightC",
            "RifleLightW",
            "RifleLongC",
            "RifleLongW",
            "RifleShortW",
            "RifleW",
            "RifleAmmo",
            "ShotgunC",
            "ShotgunW",
            "ShotgunAmmo",
            "SMGC",
            "SMGHeavyC",
            "SMGHeavyW",
            "SMGW",
            "SMGAmmo",
            "SmokeGrenade",
            "GreenAsh",
            "MGAmmo",
        ]
    );

    private static readonly FactoryQueueType HeavyArms = new(
        "Heavy Arms",
        [
            "ATRifleTC",
            "ATRifleW",
            "ATRifleAmmo",
            "ATRPGC",
            "ATRPGHeavyC",
            "ATRPGHeavyW",
            "ATRPGAmmo",
            "ATRPGTW",
            "ATRPGW",
            "ATRPGIndirectAmmo",
            "FlameTorchC",
            "FlameTorchW",
            "GrenadeLauncherC",
            "GrenadeLauncherTC",
            "HELaunchedGrenade",
            "MGTC",
            "MGTW",
            "ISGTC",
            "MiniTankAmmo",
            "Mortar",
            "MortarAmmoFL",
            "MortarAmmoSH",
            "MortarAmmo",
            "ATGrenadeW",
            "ATLaunchedGrenadeW",
            "ATRPGLightC",
            "HEGrenade",
            "StickyBomb",
            "RPGTW",
            "RpgW",
            "RPGAmmo",
        ]
    );

    private static readonly FactoryQueueType HeavyAmmunition = new(
        "Heavy Ammunition",
        [
            "AAAmmo",
            "AircraftAmmo",
            "DemolitionRocketAmmo",
            "HeavyArtilleryAmmo",
            "LightAAAmmo",
            "LightArtilleryAmmo",
            "MiniTorpedoAmmo",
            "MortarTankAmmo",
            "MortarTankAmmoBR",
            "SurfaceWaterMine",
            "WaterWallMaterials",
            "ATAmmo",
            "LightTankAmmo",
            "MiniDepthChargeAmmo",
        ]
    );

    private static readonly FactoryQueueType Utility = new(
        "Utility",
        [
            "AirSirenT",
            "BarbedwireMaterials",
            "Bayonet",
            "Binoculars",
            "ExplosiveLightC",
            "ExplosiveTripod",
            "FlameBackpackC",
            "FlameBackpackW",
            "ListeningKit",
            "MaceW",
            "MetalBeamMaterials",
            "RadioBackpack",
            "SandbagMaterials",
            "SatchelChargeT",
            "SatchelChargeW",
            "Shovel",
            "SledgeHammer",
            "SwordC",
            "Tripod",
            "WindsockT",
            "WorkWrench",
            "WaterBucket",
            "GasMask",
            "GasMaskFilter",
            "GrenadeAdapter",
            "PilotMask",
            "Radio",
            "RadioAircraft",
        ]
    );

    private static readonly FactoryQueueType Supplies = new("Supplies", ["MaintenanceSupplies"]);

    private static readonly FactoryQueueType Medical = new(
        "Medical",
        ["Bandages", "FirstAidKit", "TraumaKit", "BloodPlasma", "SoldierSupplies"]
    );

    private static readonly FactoryQueueType Uniforms = new(
        "Uniforms",
        [
            "AmmoUniformW",
            "ArmourMedicUniformC",
            "ArmourMedicUniformW",
            "ArmourUniformC",
            "ArmourUniformW",
            "EngineerUniformC",
            "EngineerUniformW",
            "GrenadeUniformC",
            "MedicUniformC",
            "MedicUniformW",
            "NavalUniformC",
            "NavalUniformW",
            "OfficerUniformC",
            "OfficerUniformW",
            "RainUniformC",
            "ScoutUniformC",
            "ScoutUniformW",
            "SnowUniformC",
            "SnowUniformW",
            "TankUniformC",
            "TankUniformW",
        ]
    );

    /// <summary>The vehicles of the Mass Production Factory: each vehicle with a crate that the
    /// Garage builds, of both factions, in the order of the paths of their blueprints in
    /// <c>War/Content/Blueprints/Vehicles</c>. The samples of issue #289 confirm positions 7, 26,
    /// and 44.</summary>
    private static readonly FactoryQueueType Vehicles = new(
        "Vehicles",
        [
            "ArmoredCar2TwinW",
            "ArmoredCarC",
            "ArmoredCarW",
            "DestroyerTankW",
            "FieldATC",
            "FieldATW",
            "FieldCannonW",
            "FieldMGC",
            "FieldMGW",
            "FieldMortarC",
            "FieldMortarW",
            "LargeFieldLightArtilleryC",
            "HalfTrackC",
            "HalfTrackW",
            "LandingCraftC",
            "LandingCraftW",
            "LightTank3C",
            "LightTank3W",
            "LightTankC",
            "LightTankW",
            "AmbulanceC",
            "AmbulanceW",
            "BusC",
            "BusW",
            "Construction",
            "Crane",
            "FlatbedTruck",
            "TruckLiquidC",
            "TruckLiquidW",
            "MediumTank2C",
            "MediumTank2W",
            "MediumTank3C",
            "MediumTankC",
            "MediumTankW",
            "LightTank2InfantryC",
            "MotorcycleC",
            "MotorcycleW",
            "ScoutTankW",
            "ScoutVehicleMobilityC",
            "ScoutVehicleW",
            "TanketteC",
            "TrailerLiquid",
            "TrailerMaterial",
            "TrailerResource",
            "TruckC",
            "TruckResourceC",
            "TruckResourceW",
            "TruckW",
        ],
        5
    );

    /// <summary>The structures of the Mass Production Factory: each structure with a crate, in the
    /// order of the paths of their blueprints in <c>War/Content/Blueprints/Structures</c>. The
    /// samples of issue #289 confirm positions 0 and 1.</summary>
    private static readonly FactoryQueueType Structures = new(
        "Structures",
        [
            "MaterialPlatform",
            "ResourceContainer",
            "ShippingContainer",
            "EmplacedAAC",
            "EmplacedAAW",
            "EmplacedATW",
            "EmplacedHeavyArtilleryC",
            "EmplacedHeavyArtilleryW",
            "EmplacedIndirectC",
            "EmplacedInfantryC",
            "EmplacedInfantryW",
            "EmplacedLightArtilleryW",
            "ConcreteMixer",
            "ConstructionEquipment",
            "LiquidContainer",
        ],
        5
    );

    public static readonly IReadOnlyList<FactoryVersion> All =
    [
        new(
            "factory.1",
            new HashSet<string>(StringComparer.Ordinal) { "Factory" },
            0,
            [SmallArms, HeavyArms, HeavyAmmunition, Utility, Supplies, Medical, Uniforms],
            6,
            4
        ),
        new(
            "mass_production.1",
            new HashSet<string>(StringComparer.Ordinal) { FactoryWorkflow.MassProduction },
            0,
            [SmallArms, HeavyArms, HeavyAmmunition, Supplies, Uniforms, Vehicles, Structures],
            25,
            9
        ),
    ];

    /// <summary>The newest version of the Mass Production Factory: its items are the items of a
    /// production request.</summary>
    public static FactoryVersion MassProductionVersion { get; } =
        All.Last(v => v.CodeNames.Contains(FactoryWorkflow.MassProduction));

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static FactoryVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, with the same count of
    /// categories, or <c>null</c>.</summary>
    public static FactoryVersion? Select(string codeName, int categoryCount, int war) =>
        PinVersions.Select(All, codeName, war, v => v.Categories.Count == categoryCount);
}
