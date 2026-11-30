namespace Custos.Server.Pins;

/// <summary>
/// One version of how a workflow reads the values of a pin. A version never changes after a
/// release. When a game update changes the values, add a new version with a later <see
/// cref="FirstWar"/>. A row keeps the ID of its version, so the server reads an old row with its
/// own version.
/// </summary>
internal interface IPinVersion
{
    /// <summary>The ID, for example <c>fort_base.1</c>.</summary>
    string Id { get; }

    /// <summary>The structures of the version.</summary>
    IReadOnlySet<string> CodeNames { get; }

    /// <summary>The first war number of the version.</summary>
    int FirstWar { get; }
}

internal static class PinVersions
{
    /// <summary>The newest version of the structure for the war that also fits the values, or
    /// <c>null</c>.</summary>
    public static T? Select<T>(
        IEnumerable<T> versions,
        string codeName,
        int war,
        Func<T, bool>? fits = null
    )
        where T : class, IPinVersion =>
        versions
            .Where(v =>
                v.CodeNames.Contains(codeName) && v.FirstWar <= war && (fits?.Invoke(v) ?? true)
            )
            .MaxBy(v => v.FirstWar);
}
