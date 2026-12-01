using System.Net;
using Custos.Server.Discord;
using Custos.Server.Telemetry;
using Custos.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NetCord.Gateway;
using NetCord.Rest;

namespace Custos.Server.Tests.Discord;

public sealed class DiscordSetupTests
{
    [Test]
    public void Without_a_token_the_server_has_no_discord_connection()
    {
        using var factory = new CustosFactory();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(factory.Services.GetService<GatewayClient>(), Is.Null);
            Assert.That(factory.Services.GetService<IDiscordDirectory>(), Is.Null);
        }
    }

    [TestCase(HttpStatusCode.OK, "ok")]
    [TestCase(HttpStatusCode.NotFound, "client_error")]
    [TestCase(HttpStatusCode.TooManyRequests, "rate_limited")]
    [TestCase(HttpStatusCode.BadGateway, "server_error")]
    public async Task Discord_requests_are_measured_by_outcome(
        HttpStatusCode status,
        string outcome
    )
    {
        using var meter = CustosTelemetry.CreateMeter();
        using var collector = new MetricCollector<double>(
            meter,
            ServerMetrics.DiscordRequestDuration
        );
        using var handler = new MeteredRestRequestHandler(
            new FixedRestHandler(status),
            new ServerMetrics(meter)
        );

        using var response = await handler.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/guilds/1")
        );

        var tags = collector.GetMeasurementSnapshot().Single().Tags;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tags[ServerMetrics.OutcomeTag], Is.EqualTo(outcome));
            Assert.That(tags[ServerMetrics.RouteTag], Is.EqualTo("GET /guilds/{id}"));
        }
    }

    [TestCase("GET", "/api/v10/guilds/1/members/2", "GET /guilds/{id}/members/{id}")]
    [TestCase(
        "POST",
        "/api/v10/interactions/3/aW50ZXJhY3Rpb24tdG9rZW4/callback",
        "POST /interactions/{id}/{id}/callback"
    )]
    [TestCase(
        "PATCH",
        "/api/v10/webhooks/4/aW50ZXJhY3Rpb24tdG9rZW4/messages/@original",
        "PATCH /webhooks/{id}/{id}/messages/@original"
    )]
    [TestCase("PUT", "/api/v10/applications/5/commands", "PUT /applications/{id}/commands")]
    public void Route_has_no_id_and_no_token(string method, string path, string route) =>
        Assert.That(
            MeteredRestRequestHandler.Route(
                new HttpRequestMessage(new HttpMethod(method), $"https://discord.com{path}")
            ),
            Is.EqualTo(route)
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
