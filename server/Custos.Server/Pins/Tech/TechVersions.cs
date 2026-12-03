namespace Custos.Server.Pins.Tech;

/// <summary>One version of the tech of a structure: the order of the items in <c>Values</c>
/// (<see cref="IPinVersion"/>).</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Items">The names of the tech items, in the order of <c>Values</c>.</param>
internal sealed record TechVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<string> Items
) : IPinVersion
{
    /// <summary>The name of an item. An item that the version does not know is <c>tech
    /// N</c>.</summary>
    public static string ItemName(TechVersion? version, int index) =>
        version is not null && index < version.Items.Count
            ? version.Items[index]
            : $"tech {index + 1}";
}

/// <summary>The known versions of the tech of each structure.</summary>
internal static class TechVersions
{
    /// <summary>
    /// The order of the items of each tech tree of the game, in <c>Items</c> of
    /// <c>War/Content/Blueprints/TechTree/BP*TechTree</c>. The position of an item there is its
    /// position in <c>Values</c>.
    /// </summary>
    public static readonly IReadOnlyList<TechVersion> All =
    [
        // BPFortBaseTechTree: the garrisons, the defenses, then the command modifications.
        new(
            "fort_base.1",
            new HashSet<string>(StringComparer.Ordinal)
            {
                "FortBaseT1",
                "FortBaseT2",
                "FortBaseT3",
            },
            0,
            [
                "Provisional Garrison",
                "Small Garrison",
                "Large Garrison",
                "Defensive Garrisons T1",
                "Defensive Garrisons T2",
                "Defensive Garrisons T3",
                "Artillery Garrison T3",
                "Support Bunkers T1 and T2",
                "Support Bunkers T3",
                "Deployment Point",
                "Advanced Bunker",
            ]
        ),
        // BPForwardBaseTechTree.
        new(
            "forward_base.1",
            new HashSet<string>(StringComparer.Ordinal) { "ForwardBase1" },
            0,
            ["Provisional Garrison", "Small Garrison", "Large Garrison"]
        ),
        // BPRelicBaseTechTree.
        new(
            "relic_base.1",
            new HashSet<string>(StringComparer.Ordinal)
            {
                "RelicBase1",
                "RelicBase2",
                "RelicBase3",
            },
            0,
            ["Provisional Garrison", "Small Garrison", "Large Garrison", "Fortifications"]
        ),
        // BPStaticBaseTechTree: the garrisons, then the town modifications.
        new(
            "town_base.1",
            new HashSet<string>(StringComparer.Ordinal) { "TownBase1", "TownBase2", "TownBase3" },
            0,
            [
                "Provisional Garrison",
                "Small Garrison",
                "Large Garrison",
                "Industry",
                "Occupied Town",
                "Fortifications",
            ]
        ),
        // BPGarrisonStationTechTree: the garrisons, then the Safe House modifications.
        new(
            "garrison_station.1",
            new HashSet<string>(StringComparer.Ordinal) { "GarrisonStation" },
            0,
            [
                "Provisional Garrison",
                "Small Garrison",
                "Large Garrison",
                "Radio Station",
                "Artillery Shelter",
            ]
        ),
    ];

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static TechVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, with the same count of items, or
    /// <c>null</c>.</summary>
    public static TechVersion? Select(string codeName, int itemCount, int war) =>
        Select(All, codeName, itemCount, war);

    internal static TechVersion? Select(
        IEnumerable<TechVersion> versions,
        string codeName,
        int itemCount,
        int war
    ) => PinVersions.Select(versions, codeName, war, v => v.Items.Count == itemCount);
}
