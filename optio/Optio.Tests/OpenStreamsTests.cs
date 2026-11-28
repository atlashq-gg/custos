using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Options;
using Optio.Streams;
using Optio.Telemetry;
using static Optio.Tests.Infrastructure.FakeMembers;

namespace Optio.Tests;

/// <summary>The count of the open streams, and the metric of the users with a stream.</summary>
public sealed class OpenStreamsTests
{
    [Test]
    public void User_counts_one_time_in_each_guild_and_the_limit_counts_all_guilds()
    {
        using var services = new ServiceCollection()
            .AddMetrics()
            .AddSingleton<OptioMetrics>()
            .BuildServiceProvider();
        var metrics = services.GetRequiredService<OptioMetrics>();
        using var users = new MetricCollector<long>(metrics.Meter, OptioMetrics.StreamUsers);
        var open = new OpenStreams(
            Options.Create(new OptioOptions { MaxStreamsPerUser = 3 }),
            metrics
        );

        var opened = new[]
        {
            open.TryOpen(Guild, Reader),
            open.TryOpen(Guild, Reader),
            open.TryOpen(OtherGuild, Reader),
            open.TryOpen(OtherGuild, Reader),
        };
        open.Close(Guild, Reader);
        open.Close(Guild, Reader);
        open.Close(OtherGuild, Reader);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(opened, Is.EqualTo(new[] { true, true, true, false }));
            Assert.That(
                users
                    .GetMeasurementSnapshot()
                    .Select(m => (m.Tags[OptioMetrics.GuildTag], m.Value)),
                Is.EqualTo(
                    new (object?, long)[]
                    {
                        (Guild.ToString(), 1),
                        (OtherGuild.ToString(), 1),
                        (Guild.ToString(), -1),
                        (OtherGuild.ToString(), -1),
                    }
                )
            );
        }
    }
}
