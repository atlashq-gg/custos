using Microsoft.Extensions.Options;
using Optio.Telemetry;

namespace Optio.Streams;

/// <summary>The number of open streams of each user, for the limit
/// <see cref="OptioOptions.MaxStreamsPerUser"/>, and of each user in each guild, for the metric
/// <see cref="OptioMetrics.StreamUsers"/>. It is the only state of the stream in memory.</summary>
internal sealed class OpenStreams(IOptions<OptioOptions> options, OptioMetrics metrics)
{
    private readonly Dictionary<ulong, int> _users = [];
    private readonly Dictionary<(ulong Guild, ulong User), int> _members = [];

    /// <summary>Counts one more stream of <paramref name="user"/> in <paramref name="guild"/>,
    /// from the client <paramref name="agent"/>. False when the user has the maximum.</summary>
    public bool TryOpen(ulong guild, ulong user, ClientAgent? agent)
    {
        bool first;
        lock (_users)
        {
            var count = _users.GetValueOrDefault(user);
            if (count >= options.Value.MaxStreamsPerUser)
                return false;
            _users[user] = count + 1;
            first = Change(_members, (guild, user), 1);
        }
        metrics.StreamOpened(agent);
        if (first)
            metrics.StreamUser(guild, 1);
        return true;
    }

    public void Close(ulong guild, ulong user, ClientAgent? agent)
    {
        bool last;
        lock (_users)
        {
            Change(_users, user, -1);
            last = Change(_members, (guild, user), -1);
        }
        metrics.StreamClosed(agent);
        if (last)
            metrics.StreamUser(guild, -1);
    }

    /// <summary>Changes a count. True when it changes from 0 to 1 or from 1 to 0.</summary>
    private static bool Change<TKey>(Dictionary<TKey, int> counts, TKey key, int change)
        where TKey : notnull
    {
        var count = counts.GetValueOrDefault(key) + change;
        if (count > 0)
            counts[key] = count;
        else
            counts.Remove(key);
        return change > 0 ? count == 1 : count == 0;
    }
}
