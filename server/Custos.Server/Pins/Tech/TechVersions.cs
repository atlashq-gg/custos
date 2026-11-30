namespace Custos.Server.Pins.Tech;

/// <summary>
/// One version of the tech of a structure: the order of the items in <c>Values</c>. A version
/// never changes after a release. When a game update changes the tech, add a new version with a
/// later <see cref="FirstWar"/>. A row keeps the ID of its version, so the server reads an old row
/// with its own version.
/// </summary>
/// <param name="Id">The ID, for example <c>fort_base.1</c>.</param>
/// <param name="CodeNames">The structures that have this tech.</param>
/// <param name="FirstWar">The first war number of the version.</param>
/// <param name="Items">The names of the tech items, in the order of <c>Values</c>.</param>
internal sealed record TechVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<string> Items
)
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
    /// <summary>The order of the tech tree of the bunker base: the garrisons, the defenses, then
    /// the command modifications.</summary>
    public static readonly IReadOnlyList<TechVersion> All =
    [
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
    ) =>
        versions
            .Where(v =>
                v.CodeNames.Contains(codeName) && v.FirstWar <= war && v.Items.Count == itemCount
            )
            .MaxBy(v => v.FirstWar);
}
