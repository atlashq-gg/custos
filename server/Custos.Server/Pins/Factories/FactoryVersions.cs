namespace Custos.Server.Pins.Factories;

/// <summary>One version of the production queues of a factory: the order of the categories in
/// <c>Values</c> and the size of each queue (<see cref="IPinVersion"/>).</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Categories">The names of the categories, in the order of <c>Values</c>.</param>
/// <param name="QueueSize">The maximum count of orders in the queue of one category.</param>
internal sealed record FactoryVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<string> Categories,
    int QueueSize
) : IPinVersion
{
    /// <summary>The name of a category. A category that the version does not know is
    /// <c>category N</c>.</summary>
    public static string CategoryName(FactoryVersion? version, int index) =>
        version is not null && index < version.Categories.Count
            ? version.Categories[index]
            : $"category {index + 1}";
}

/// <summary>
/// The known versions of the factories. The categories come from <c>ProductionCategories</c> of
/// <c>SpecializedFactoryComponent</c> in <c>War/Content/Blueprints/Structures/BPFactory</c> and
/// <c>BPMassProduction</c>, and the queue size from <c>MaxQueueSize</c> there. The Mass Production
/// Factory adds the vehicles and the structures after its categories
/// (<c>bAutoAddVehicleProductionCategory</c>, <c>bAutoAddStructureProductionCategory</c>). The
/// samples of issue #218 confirm the order.
/// </summary>
internal static class FactoryVersions
{
    public static readonly IReadOnlyList<FactoryVersion> All =
    [
        new(
            "factory.1",
            new HashSet<string>(StringComparer.Ordinal) { "Factory" },
            0,
            [
                "Small Arms",
                "Heavy Arms",
                "Heavy Ammunition",
                "Utility",
                "Supplies",
                "Medical",
                "Uniforms",
            ],
            6
        ),
        new(
            "mass_production.1",
            new HashSet<string>(StringComparer.Ordinal) { FactoryWorkflow.MassProduction },
            0,
            [
                "Small Arms",
                "Heavy Arms",
                "Heavy Ammunition",
                "Supplies",
                "Uniforms",
                "Vehicles",
                "Structures",
            ],
            25
        ),
    ];

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static FactoryVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, with the same count of
    /// categories, or <c>null</c>.</summary>
    public static FactoryVersion? Select(string codeName, int categoryCount, int war) =>
        PinVersions.Select(All, codeName, war, v => v.Categories.Count == categoryCount);
}
