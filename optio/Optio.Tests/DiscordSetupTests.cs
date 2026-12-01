using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using NetCord.Rest;
using Optio.Discord;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The registration of the Discord gateway and of the member directory.</summary>
public sealed class DiscordSetupTests
{
    // Not a token, but its first part is a bot ID in Base64, as NetCord needs. The test does not
    // start the gateway.
    private static readonly string Token =
        Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("1")) + ".placeholder";

    [Test]
    public async Task Host_makes_the_member_directory_before_it_starts_the_gateway()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [$"{OptioOptions.SectionName}:DiscordToken"] = Token }
        );
        builder.Services.Configure<OptioOptions>(
            builder.Configuration.GetSection(OptioOptions.SectionName)
        );
        // Without the stream services: the disposal of a NATS connection and an event stream that
        // never started damaged a shared buffer in some runs, and a later test then failed in
        // the module initializer of JsonSchema.Net.
        builder.Services.AddMetrics().AddSingleton<OptioMetrics>();
        builder.AddOptioDiscord();
        var made = false;
        builder.Services.AddSingleton<IMemberDirectory>(_ =>
        {
            made = true;
            return new FakeMembers();
        });
        await using var services = builder.Services.BuildServiceProvider();

        _ = services.GetServices<IHostedService>().ToList();

        Assert.That(made, Is.True);
    }

    [TestCase(HttpStatusCode.OK, "ok")]
    [TestCase(HttpStatusCode.NotFound, "client_error")]
    [TestCase(HttpStatusCode.TooManyRequests, "rate_limited")]
    [TestCase(HttpStatusCode.BadGateway, "server_error")]
    public async Task Discord_requests_are_measured_by_outcome_and_route(
        HttpStatusCode status,
        string outcome
    )
    {
        await using var services = new ServiceCollection()
            .AddMetrics()
            .AddSingleton<OptioMetrics>()
            .BuildServiceProvider();
        var metrics = services.GetRequiredService<OptioMetrics>();
        using var collector = new MetricCollector<double>(
            metrics.Meter,
            OptioMetrics.DiscordRequestDuration
        );
        using var handler = new MeteredRestRequestHandler(new FixedRestHandler(status), metrics);

        using var response = await handler.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/guilds/1/members/2")
        );

        var tags = collector.GetMeasurementSnapshot().Single().Tags;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tags[OptioMetrics.OutcomeTag], Is.EqualTo(outcome));
            Assert.That(tags[OptioMetrics.RouteTag], Is.EqualTo("GET /guilds/{id}/members/{id}"));
        }
    }

    [Test]
    public void Route_has_no_token_of_an_interaction() =>
        Assert.That(
            MeteredRestRequestHandler.Route(
                new HttpRequestMessage(
                    HttpMethod.Post,
                    "https://discord.com/api/v10/interactions/3/aW50ZXJhY3Rpb24/callback"
                )
            ),
            Is.EqualTo("POST /interactions/{id}/{id}/callback")
        );

    private sealed class FixedRestHandler(HttpStatusCode status) : IRestRequestHandler
    {
        public Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(new HttpResponseMessage(status));

        public void AddDefaultHeader(string name, IEnumerable<string> values) { }

        public void Dispose() { }
    }
}
