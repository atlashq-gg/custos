using Custos.Server.Telemetry;
using Microsoft.Extensions.Caching.Memory;

namespace Custos.Server.Discord;

/// <summary>
/// The names of the members of a guild, for the tool results (issue #184). A name comes from Get
/// Guild Member and stays in the memory cache for <see cref="Lifetime"/>. The database keeps no
/// names. A user who is not a member has no name. When Discord fails, the name is null and the
/// cache keeps nothing.
/// </summary>
internal sealed class MemberNames(
    IDiscordDirectory directory,
    IMemoryCache cache,
    ServerMetrics metrics
)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The name of each distinct user, with one request for each user that is not in the
    /// cache.</summary>
    public async Task<IReadOnlyDictionary<ulong, string?>> GetAsync(
        ulong guildId,
        IEnumerable<ulong> userIds,
        CancellationToken cancellationToken
    )
    {
        var ids = userIds.Distinct().ToList();
        var names = await Task.WhenAll(ids.Select(id => NameAsync(guildId, id, cancellationToken)));
        return ids.Zip(names).ToDictionary(p => p.First, p => p.Second);
    }

    private async Task<string?> NameAsync(ulong guildId, ulong userId, CancellationToken token)
    {
        var key = $"discord-name:{guildId}:{userId}";
        var hit = cache.TryGetValue(key, out string? name);
        metrics.CacheLookup("member_name", hit);
        if (hit)
            return name;
        try
        {
            var member = await directory.GetMemberAsync(guildId, userId, token);
            return cache.Set(key, member.Name, Lifetime);
        }
        catch (DiscordUnavailableException)
        {
            return null;
        }
    }
}
