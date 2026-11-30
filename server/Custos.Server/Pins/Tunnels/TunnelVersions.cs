namespace Custos.Server.Pins.Tunnels;

/// <summary>One version of the filters of a maintenance tunnel: the category of each bit of
/// <c>DetailValue</c> (<see cref="IPinVersion"/>). A set bit means that the tunnel maintains the
/// structures of the category.</summary>
/// <param name="Id">See <see cref="IPinVersion.Id"/>.</param>
/// <param name="CodeNames">See <see cref="IPinVersion.CodeNames"/>.</param>
/// <param name="FirstWar">See <see cref="IPinVersion.FirstWar"/>.</param>
/// <param name="Categories">The names of the categories, in the order of the bits from bit
/// 0.</param>
internal sealed record TunnelVersion(
    string Id,
    IReadOnlySet<string> CodeNames,
    int FirstWar,
    IReadOnlyList<string> Categories
) : IPinVersion
{
    /// <summary>The bits of the categories. The other bits carry no setting.</summary>
    public int Bits => (1 << Categories.Count) - 1;

    /// <summary>The categories that are on and off in the mask.</summary>
    public (IReadOnlyList<string> On, IReadOnlyList<string> Off) Filters(short mask)
    {
        var on = Categories.Where((_, bit) => (mask >> bit & 1) == 1).ToList();
        return (on, [.. Categories.Except(on)]);
    }
}

/// <summary>The known versions of the maintenance tunnel.</summary>
internal static class TunnelVersions
{
    /// <summary>The categories in the order of the game UI. The in-game test of #166 gave bit
    /// <c>n</c> for category <c>n + 1</c>.</summary>
    public static readonly IReadOnlyList<TunnelVersion> All =
    [
        new(
            "tunnel.1",
            new HashSet<string>(StringComparer.Ordinal) { "MaintenanceTunnel" },
            0,
            [
                "Defenses",
                "Bunkers",
                "General",
                "Facilities",
                "Mines",
                "Power",
                "Liquid",
                "Foundations",
                "Shippables",
            ]
        ),
    ];

    /// <summary>The code names of all versions.</summary>
    public static readonly IReadOnlySet<string> CodeNames = All.SelectMany(v => v.CodeNames)
        .ToHashSet(StringComparer.Ordinal);

    public static TunnelVersion? Find(string? id) => All.FirstOrDefault(v => v.Id == id);

    /// <summary>The newest version of the structure for the war, or <c>null</c>.</summary>
    public static TunnelVersion? Select(string codeName, int war) =>
        PinVersions.Select(All, codeName, war);
}
