using System.Diagnostics.Metrics;
using Custos.Server.Discord;
using Custos.Server.Telemetry;
using Custos.Server.Tests.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Custos.Server.Tests.Discord;

/// <summary>The names of the members in the tool results (issue #184).</summary>
public sealed class MemberNamesTests
{
    private const ulong Guild = 300000000000000001;
    private const ulong User = 400000000000000001;
    private const ulong Stranger = 400000000000000002;

    private readonly FakeDiscordDirectory _discord = new FakeDiscordDirectory().Add(Guild, User);
    private MemoryCache _cache = null!;
    private Meter _meter = null!;
    private MetricCollector<long> _lookups = null!;
    private MemberNames _names = null!;

    [SetUp]
    public void SetUp()
    {
        _cache = new MemoryCache(new MemoryCacheOptions());
        _meter = CustosTelemetry.CreateMeter();
        _lookups = new MetricCollector<long>(_meter, ServerMetrics.CacheLookups);
        _names = new MemberNames(_discord, _cache, new ServerMetrics(_meter));
    }

    [TearDown]
    public void TearDown()
    {
        _lookups.Dispose();
        _meter.Dispose();
        _cache.Dispose();
    }

    [Test]
    public async Task Each_distinct_user_is_read_once_and_then_comes_from_the_cache()
    {
        var first = await _names.GetAsync(Guild, [User, Stranger, User], default);
        var second = await _names.GetAsync(Guild, [User, Stranger], default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first[User], Is.EqualTo($"Member {User}"));
            Assert.That(first[Stranger], Is.Null);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(_discord.Calls, Is.EqualTo(2));
            Assert.That(
                _lookups
                    .GetMeasurementSnapshot()
                    .Select(m =>
                        $"{m.Tags[ServerMetrics.CacheTag]}:{m.Tags[ServerMetrics.ResultTag]}"
                    ),
                Is.EqualTo(new[] { "miss", "miss", "hit", "hit" }.Select(r => $"member_name:{r}"))
            );
        }
    }

    [Test]
    public async Task Name_is_null_and_not_kept_when_Discord_fails()
    {
        _discord.Unavailable = true;
        var failed = await _names.GetAsync(Guild, [User], default);
        _discord.Unavailable = false;
        var read = await _names.GetAsync(Guild, [User], default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failed[User], Is.Null);
            Assert.That(read[User], Is.EqualTo($"Member {User}"));
        }
    }
}
