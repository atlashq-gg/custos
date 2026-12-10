using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Optio.Endpoints;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The version of Custos from the header <c>User-Agent</c>, and its tag on the request
/// metric.</summary>
public sealed class ClientVersionTests
{
    [TestCase("Custos/0.5.0", "0.5.0")]
    [TestCase("Custos/0.3.0-alpha.1", "0.3.0-alpha.1")]
    [TestCase("Custos/0.5.0 (Linux)", "0.5.0")]
    [TestCase("Custos/0.5", null)]
    [TestCase("Custos/0.5.0x", null)]
    [TestCase("Custos/0.5.0-this.suffix.is.longer.than.32.characters", null)]
    [TestCase("Mozilla/5.0", null)]
    [TestCase("", null)]
    public void Version_comes_only_from_a_valid_Custos_agent(string agent, string? version)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.UserAgent = agent;

        Assert.That(ClientVersion.Of(context.Request), Is.EqualTo(version));
    }

    [Test]
    public async Task Only_an_authenticated_request_has_the_version_on_the_request_metric()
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
                .Select(m => m.Tags.GetValueOrDefault(OptioMetrics.UserAgentVersionTag)),
            Is.EquivalentTo(new object?[] { "0.5.0", null })
        );
    }
}
