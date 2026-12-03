namespace Custos.Server.Catalog;

/// <summary>The entry of an alias: a name that players use, also slang (issue #207).</summary>
/// <param name="CodeName">The code name of the catalog entry.</param>
/// <param name="Languages">The languages whose players use the alias, as BCP 47 codes, for example
/// <c>en</c>. The search matches an alias in each language.</param>
public sealed record CatalogAlias(string CodeName, IReadOnlyList<string> Languages);

public sealed partial class GameCatalog
{
    /// <summary>
    /// The aliases, by name without regard to case. An entry can have more than one, and an alias
    /// belongs to one entry only: a repeated alias stops the start. The catalog file comes from
    /// the wiki, which does not have them, so they are here. Keep them in the order of the code
    /// names. An alias matches only as a full name: <c>emats</c> is not a part of <c>hemats</c>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, CatalogAlias> Aliases = new Dictionary<
        string,
        CatalogAlias
    >(StringComparer.OrdinalIgnoreCase)
    {
        { "igni", new("ATRPGLightC", ["en"]) },
        { "bigni", new("ATRPGShortC", ["en"]) },
        { "bmats", new("Cloth", ["en"]) },
        { "bmat", new("Cloth", ["en"]) },
        { "emats", new("Explosive", ["en"]) },
        { "emat", new("Explosive", ["en"]) },
        { "hemats", new("HeavyExplosive", ["en"]) },
        { "hemat", new("HeavyExplosive", ["en"]) },
        { "msupps", new("MaintenanceSupplies", ["en"]) },
        { "msupp", new("MaintenanceSupplies", ["en"]) },
        { "shirts", new("SoldierSupplies", ["en"]) },
    };
}
