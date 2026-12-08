using System.Diagnostics.Metrics;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Custos.Server.Tests.Infrastructure;
using Custos.Server.Tests.Pins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using static Custos.Server.Tests.Infrastructure.UploadRequests;

namespace Custos.Server.Tests;

public sealed class TelemetryTests
{
    private CustosFactory _factory = null!;

    /// <summary>The meter of the server. The container disposes it.</summary>
    private Meter ServerMeter => _factory.Services.GetRequiredService<Meter>();

    [SetUp]
    public void SetUp() => _factory = new CustosFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public void Meter_has_the_name_and_the_version_of_the_server()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ServerMeter.Name, Is.EqualTo("Custos.Server"));
            Assert.That(ServerMeter.Version, Is.EqualTo(ServerVersion.Value));
        }
    }

    [Test]
    public void Service_name_is_Custos_without_the_variable() =>
        Assert.That(ServiceName(_factory), Is.EqualTo(CustosTelemetry.ServiceName));

    [Test]
    public void Variable_replaces_the_service_name()
    {
        using var named = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting(CustosTelemetry.ServiceNameVariable, "custos-test")
        );

        Assert.That(ServiceName(named), Is.EqualTo("custos-test"));
    }

    private static object? ServiceName<T>(WebApplicationFactory<T> factory)
        where T : class =>
        factory
            .Services.GetRequiredService<TracerProvider>()
            .GetResource()
            .Attributes.Single(a => a.Key == "service.name")
            .Value;

    [Test]
    public async Task Upload_is_counted_by_outcome()
    {
        using var uploads = new MetricCollector<long>(ServerMeter, ServerMetrics.Uploads);
        using var parsed = new MetricCollector<double>(
            ServerMeter,
            ServerMetrics.UploadParseDuration
        );
        using var client = _factory.CreateAuthorizedClient();

        (await client.PostAsync(UploadPath, Body(SaveFile))).Dispose();
        (await client.PostAsync(UploadPath, Body([0x47]))).Dispose();
        (
            await client.PostAsync(UploadPath, Body(new byte[CustosFactory.UploadMaxBytes + 1]))
        ).Dispose();

        Assert.That(
            uploads.GetMeasurementSnapshot().Select(m => m.Tags[ServerMetrics.OutcomeTag]),
            Is.EqualTo(new[] { "accepted", "not_map_data", "too_large" })
        );
        Assert.That(parsed.GetMeasurementSnapshot(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Factory_batches_are_counted_when_they_start_and_when_they_end()
    {
        var t1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
        using var factory = WorkflowUploads.Factory();
        var meter = factory.Services.GetRequiredService<Meter>();
        using var crates = new MetricCollector<long>(meter, ServerMetrics.ProductionCrates);
        using var active = new MetricCollector<int>(meter, ServerMetrics.ActiveBatches);
        await WorkflowUploads.UploadAsync(
            factory,
            WorkflowUploads.FactoryBatches(
                t1,
                (0, 3600, WorkflowUploads.Crates(7, 9)),
                (5, 600, WorkflowUploads.Crates(26, 5))
            )
        );
        var started = Measurements(crates);
        crates.Clear();

        // At t1 + 30 minutes, the vehicles ended and the grenades are active.
        var monitor = factory.Services.GetServices<IHostedService>().OfType<ProductionMonitor>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await monitor
                .Single()
                .RecordAsync(scope.ServiceProvider, t1, t1.AddMinutes(30), default);
        }
        active.RecordObservableInstruments();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                started,
                Is.EquivalentTo(
                    new[] { "Small Arms GrenadeC started 9", "Vehicles FlatbedTruck started 5" }
                )
            );
            Assert.That(
                Measurements(crates),
                Is.EqualTo(new[] { "Vehicles FlatbedTruck finished 5" })
            );
            var gauge = active.GetMeasurementSnapshot().Single();
            Assert.That(gauge.Value, Is.EqualTo(1));
            Assert.That(
                gauge.Tags[ServerMetrics.GuildTag],
                Is.EqualTo(WorkflowUploads.Guild.ToString())
            );
            Assert.That(gauge.Tags[ServerMetrics.CategoryTag], Is.EqualTo("Small Arms"));
        }
    }

    /// <summary>The measurements of the crates as text, with the guild and war checked.</summary>
    private static List<string> Measurements(MetricCollector<long> crates) =>
        [
            .. crates
                .GetMeasurementSnapshot()
                .Select(m =>
                {
                    Assert.That(
                        m.Tags[ServerMetrics.GuildTag],
                        Is.EqualTo(WorkflowUploads.Guild.ToString())
                    );
                    Assert.That(m.Tags["war"], Is.EqualTo(142));
                    return $"{m.Tags[ServerMetrics.CategoryTag]} {m.Tags["item"]} "
                        + $"{m.Tags["stage"]} {m.Value}";
                }),
        ];

    [Test]
    public async Task War_api_requests_are_counted_by_outcome()
    {
        using var answers = new MetricCollector<long>(ServerMeter, ServerMetrics.WarApiAnswers);
        var warApi = _factory.Services.GetRequiredService<WarApiClient>();
        var cache = _factory.Services.GetRequiredService<IMemoryCache>();

        _factory.WarApi.Fail = true;
        await warApi.GetCurrentWarAsync(CancellationToken.None);
        cache.Remove("war:current");
        _factory.WarApi.Fail = false;
        await warApi.GetCurrentWarAsync(CancellationToken.None);
        cache.Remove("war:current");
        _factory.WarApi.Fail = true;
        await warApi.GetCurrentWarAsync(CancellationToken.None);

        Assert.That(
            answers.GetMeasurementSnapshot().Select(m => m.Tags[ServerMetrics.OutcomeTag]),
            Is.EqualTo(new[] { "none", "fresh", "stale" })
        );
    }
}
