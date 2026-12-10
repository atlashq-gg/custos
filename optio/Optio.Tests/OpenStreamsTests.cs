using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Options;
using Optio.Streams;
using Optio.Telemetry;
using static Optio.Tests.Infrastructure.FakeMembers;

namespace Optio.Tests;

/// <summary>The count of the open streams, and the metrics of the streams and of the users with
/// a stream.</summary>
public sealed class OpenStreamsTests
{
    [Test]
    public void Stream_counts_with_the_name_and_the_version_of_the_client()
    {
        using var services = Services();
        var metrics = services.GetRequiredService<OptioMetrics>();
        using var streams = new MetricCollector<long>(metrics.Meter, OptioMetrics.Streams);
        var open = new OpenStreams(Options.Create(new OptioOptions()), metrics);

        var custos = new ClientAgent("Custos", "0.5.0");
        open.TryOpen(Guild, Reader, custos);
        open.TryOpen(Guild, Reader, null);
        open.Close(Guild, Reader, custos);

        Assert.That(
            streams
                .GetMeasurementSnapshot()
                .Select(m =>
                    (
                        m.Tags.GetValueOrDefault(OptioMetrics.UserAgentNameTag),
                        m.Tags.GetValueOrDefault(OptioMetrics.UserAgentVersionTag),
                        m.Value
                    )
                ),
            Is.EqualTo(
                new (object?, object?, long)[]
                {
                    ("Custos", "0.5.0", 1),
                    (null, null, 1),
                    ("Custos", "0.5.0", -1),
                }
            )
        );
    }

    [Test]
    public void User_counts_one_time_in_each_guild_and_the_limit_counts_all_guilds()
    {
        using var services = Services();
        var metrics = services.GetRequiredService<OptioMetrics>();
        using var users = new MetricCollector<long>(metrics.Meter, OptioMetrics.StreamUsers);
        var open = new OpenStreams(
            Options.Create(new OptioOptions { MaxStreamsPerUser = 3 }),
            metrics
        );

        var opened = new[]
        {
            open.TryOpen(Guild, Reader, null),
            open.TryOpen(Guild, Reader, null),
            open.TryOpen(OtherGuild, Reader, null),
            open.TryOpen(OtherGuild, Reader, null),
        };
        open.Close(Guild, Reader, null);
        open.Close(Guild, Reader, null);
        open.Close(OtherGuild, Reader, null);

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

    private static ServiceProvider Services() =>
        new ServiceCollection().AddMetrics().AddSingleton<OptioMetrics>().BuildServiceProvider();
}
