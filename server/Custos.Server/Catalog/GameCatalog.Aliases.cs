namespace Custos.Server.Catalog;

/// <summary>A name that players use for a catalog entry, also slang (issue #207).</summary>
/// <param name="Name">The alias.</param>
/// <param name="Languages">The languages whose players use it, as BCP 47 codes, for example
/// <c>en</c>. The search matches an alias in each language.</param>
public sealed record CatalogAlias(string Name, IReadOnlyList<string> Languages);

public sealed partial class GameCatalog
{
    /// <summary>
    /// The aliases of an entry, by code name. An entry can have more than one. The catalog file
    /// comes from the wiki, which does not have them, so they are here. An alias matches only as
    /// a full name: <c>emats</c> is not a part of <c>hemats</c>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, CatalogAlias[]> Aliases = new Dictionary<
        string,
        CatalogAlias[]
    >(StringComparer.OrdinalIgnoreCase)
    {
        ["ATRPGLightC"] = [new("igni", ["en"])],
        ["ATRPGShortC"] = [new("bigni", ["en"])],
        ["Cloth"] = [new("bmats", ["en"]), new("bmat", ["en"])],
        ["Explosive"] = [new("emats", ["en"]), new("emat", ["en"])],
        ["HeavyExplosive"] = [new("hemats", ["en"]), new("hemat", ["en"])],
        ["MaintenanceSupplies"] = [new("msupps", ["en"]), new("msupp", ["en"])],
        ["SoldierSupplies"] = [new("shirts", ["en"])],
    };
}
