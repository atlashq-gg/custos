using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Optio.Endpoints;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The name and the version of a client from the header <c>User-Agent</c>, and their
/// tags on the request metric.</summary>
public sealed class ClientAgentTests
{
    [TestCase("Custos/0.5.0", "Custos", "0.5.0")]
    [TestCase("Custos/0.3.0-alpha.1", "Custos", "0.3.0-alpha.1")]
    [TestCase("Custos/0.5.0 (Linux)", "Custos", "0.5.0")]
    [TestCase("Other-Client/1.2.3", "Other-Client", "1.2.3")]
    [TestCase("Custos/0.5", null, null)]
    [TestCase("Custos/0.5.0x", null, null)]
    [TestCase("Custos/0.5.0-this.suffix.is.longer.than.32.characters", null, null)]
    [TestCase("A-client-name-of-more-than-32-chars/1.0.0", null, null)]
    [TestCase("1Custos/0.5.0", null, null)]
    [TestCase("Mozilla/5.0", null, null)]
    [TestCase("", null, null)]
    public void Agent_comes_only_from_a_valid_first_product(
        string header,
        string? name,
        string? version
    )
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.UserAgent = header;

        Assert.That(
            ClientAgent.Of(context.Request),
            Is.EqualTo(name is null ? null : new ClientAgent(name, version!))
        );
    }

    [Test]
    public async Task Only_an_authenticated_request_has_the_agent_on_the_request_metric()
    {
        using var factory = new OptioFactory();
        using var requests = new MetricCollector<double>(
            factory.Services.GetRequiredService<IMeterFactory>(),
            "Microsoft.AspNetCore.Hosting",
            "http.server.request.duration"
        );
        using var custos = factory.CreateCustosClient();
        using var anonymous = factory.CreateClient();
        custos.DefaultRequestHeaders.UserAgent.ParseAdd("Custos/0.5.0");
        anonymous.DefaultRequestHeaders.UserAgent.ParseAdd("Custos/0.4.0");

        await custos.GetAsync(Health.AlivePath);
        await anonymous.GetAsync(Health.AlivePath);
        await requests.WaitForMeasurementsAsync(2, TimeSpan.FromSeconds(10));

        Assert.That(
            requests
                .GetMeasurementSnapshot()
                .Select(m =>
                    (
                        m.Tags.GetValueOrDefault(OptioMetrics.UserAgentNameTag),
                        m.Tags.GetValueOrDefault(OptioMetrics.UserAgentVersionTag)
                    )
                ),
            Is.EquivalentTo(new (object?, object?)[] { ("Custos", "0.5.0"), (null, null) })
        );
    }
}
