namespace Custos.Server.Pins.Refineries;

/// <summary>A recipe of a refinery.</summary>
/// <param name="Source">The code name of the source material.</param>
/// <param name="Refined">The code name of the refined material.</param>
/// <param name="Ratio">The source material for one refined material (1 /
/// <c>YieldModifier</c>).</param>
/// <param name="Limit">The most that a personal output holds (<c>MaxRefinedItemCount</c>). A
/// squad output holds double.</param>
internal sealed record RefineryRecipe(string Source, string Refined, int Ratio, int Limit)
{
    /// <summary>The most source material that one player can put in a queue, also in a squad
    /// queue: for example 25000 Salvage for Basic Materials.</summary>
    public int SourceLimit => Ratio * Limit;
}

/// <summary>One version of the recipes of a refinery (<see cref="IPinVersion"/>).</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Recipes">The recipes, in the order of <c>Index</c> of an order.</param>
internal sealed record RefineryVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<RefineryRecipe> Recipes
) : IPinVersion
{
    /// <summary>A squad output holds double the limit of a personal output (Foxhole
    /// wiki).</summary>
    public const int SquadFactor = 2;

    public RefineryRecipe? Recipe(int index) =>
        index >= 0 && index < Recipes.Count ? Recipes[index] : null;
}

/// <summary>
/// The known versions of the refinery. The recipes come from <c>RefinableItems</c> of
/// <c>War/Content/Blueprints/Structures/BPRefinery</c>, in their order there, with the ratio of
/// <c>YieldModifier</c> and the limit of <c>MaxRefinedItemCount</c>. The Foxhole wiki gives the
/// same ratios and limits. The sample of issue #217 confirms the order.
/// </summary>
internal static class RefineryVersions
{
    public static readonly IReadOnlyList<RefineryVersion> All =
    [
        new(
            "refinery.1",
            new HashSet<string>(StringComparer.Ordinal) { "Refinery" },
            0,
            [
                new("Metal", "Cloth", 2, 12500),
                new("Metal", "Diesel", 10, 6000),
                new("Metal", "Explosive", 5, 12000),
                new("Metal", "GroundMaterials", 6, 6000),
                new("Components", "Wood", 20, 6000),
                new("Sulfur", "HeavyExplosive", 5, 6000),
                new("Coal", "GroundMaterials", 5, 6000),
                new("Iron", "IronA", 1, 1000),
                new("Copper", "CopperA", 1, 1000),
                new("Aluminum", "AluminumA", 1, 1000),
            ]
        ),
    ];

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static RefineryVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, or <c>null</c>.</summary>
    public static RefineryVersion? Select(string codeName, int war) =>
        PinVersions.Select(All, codeName, war);
}
