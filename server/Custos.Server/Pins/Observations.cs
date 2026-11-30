using System.Security.Cryptography;
using System.Text;

namespace Custos.Server.Pins;

/// <summary>The result of the comparison of a sighting with the current state of an
/// entity.</summary>
internal enum Observation
{
    /// <summary>Another upload already gave the same or newer data.</summary>
    Stale,

    /// <summary>The content is equal to the current state: only <c>last_seen_at</c>
    /// moves.</summary>
    Seen,

    /// <summary>A new entity or a new state: the current row changes, and the history gets a
    /// row.</summary>
    Changed,
}

/// <summary>
/// The rules that the structures and all pin workflows share. The history keeps a change, not a
/// sighting: if the content of an entity is equal to its current state, the store only moves
/// <c>last_seen_at</c>.
/// </summary>
internal static class Observations
{
    /// <summary>
    /// An item that is not newer than the last sighting is stale: another upload already gave the
    /// same or newer data. The history does not get older states that arrive late.
    /// </summary>
    public static Observation Compare(
        DateTimeOffset? lastSeenAt,
        byte[]? currentHash,
        DateTimeOffset seenAt,
        byte[] hash
    ) =>
        lastSeenAt is null ? Observation.Changed
        : seenAt <= lastSeenAt ? Observation.Stale
        : hash.AsSpan().SequenceEqual(currentHash) ? Observation.Seen
        : Observation.Changed;

    public static byte[] Hash(string content) => SHA256.HashData(Encoding.UTF8.GetBytes(content));

    /// <summary>PostgreSQL keeps microseconds. The file has ticks of 100 ns.</summary>
    public static DateTimeOffset Microseconds(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % 10));
}
