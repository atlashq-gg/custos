namespace Custos.Server.Catalog;

public sealed partial class GameCatalog
{
    /// <summary>
    /// The other names of an entry, by code name: the names that players use, also slang (issue
    /// #207). An entry can have more than one. The catalog file comes from the wiki, which does
    /// not have them, so they are here. An alias matches only as a full name: <c>emats</c> is not
    /// a part of <c>hemats</c>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Aliases = new Dictionary<
        string,
        string[]
    >(StringComparer.OrdinalIgnoreCase)
    {
        ["ATRPGLightC"] = ["igni"],
        ["ATRPGShortC"] = ["bigni"],
        ["Cloth"] = ["bmats", "bmat"],
        ["Explosive"] = ["emats", "emat"],
        ["HeavyExplosive"] = ["hemats", "hemat"],
        ["MaintenanceSupplies"] = ["msupps", "msupp"],
        ["SoldierSupplies"] = ["shirts"],
    };
}
