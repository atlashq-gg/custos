using System.Diagnostics.Metrics;
using Custos.Server.Pins.Tunnels;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Custos.Server.Tests.Infrastructure;
using Custos.Server.Tests.Pins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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
    public async Task Factory_batches_give_the_crates_of_the_war_up_to_now()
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

        // At t1 + 30 minutes, the vehicles ended and the grenades are active.
        var monitor = factory.Services.GetServices<IHostedService>().OfType<MetricsMonitor>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await monitor.Single().RecordAsync(scope.ServiceProvider, t1.AddMinutes(30), default);
        }
        crates.RecordObservableInstruments();
        active.RecordObservableInstruments();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                Measurements(crates),
                Is.EquivalentTo(
                    new[]
                    {
                        "Small Arms GrenadeC started 9",
                        "Small Arms GrenadeC finished 0",
                        "Vehicles FlatbedTruck started 5",
                        "Vehicles FlatbedTruck finished 5",
                    }
                )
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

    [Test]
    public async Task Gauges_show_the_state_of_the_pin_workflows()
    {
        var t1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
        using var factory = WorkflowUploads.Factory();
        var meter = factory.Services.GetRequiredService<Meter>();
        using var supplies = new MetricCollector<int>(meter, ServerMetrics.TunnelSupplies);
        using var tech = new MetricCollector<int>(meter, ServerMetrics.TechUnlocked);
        using var itemCrates = new MetricCollector<int>(meter, ServerMetrics.StockpileItemCrates);
        using var vehicles = new MetricCollector<int>(meter, ServerMetrics.StockpileVehicles);
        using var vehicleCrates = new MetricCollector<int>(
            meter,
            ServerMetrics.StockpileVehicleCrates
        );
        using var nodes = new MetricCollector<int>(meter, ServerMetrics.FieldNodes);
        Pinned Pin(float x, string codeName) => new("OriginHex", x, x, codeName, t1, []);
        await WorkflowUploads.UploadAsync(
            factory,
            Pin(0.1f, "MaintenanceTunnel") with
            {
                Public = [("Items", TunnelWorkflow.Supplies, 300)],
                DetailValues = (-1, 10000),
            }
        );
        await WorkflowUploads.UploadAsync(
            factory,
            Pin(0.2f, "FortBaseT1") with
            {
                Values = [100, 100, 50, 0, 0, 0, 0, 0, 0, 0, 0],
            }
        );
        await WorkflowUploads.UploadAsync(
            factory,
            Pin(0.3f, "StorageFacility") with
            {
                Public = [("ItemCrates", "RifleC", 20), ("Vehicles", "FlatbedTruck", 1)],
                Reserves =
                [
                    (
                        "Main",
                        [("VehicleCrates", "TruckC", 3), ("ItemCrates", "SoldierSupplies", 0)]
                    ),
                ],
            }
        );
        await WorkflowUploads.UploadAsync(
            factory,
            Pin(0.4f, "SalvageField") with
            {
                DetailValues = (5, 0),
            }
        );

        var monitor = factory.Services.GetServices<IHostedService>().OfType<MetricsMonitor>();
        Dictionary<string, string> labels;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await monitor.Single().RecordAsync(scope.ServiceProvider, t1, default);
            labels = await scope
                .ServiceProvider.GetRequiredService<CustosDbContext>()
                .Structures.ToDictionaryAsync(
                    s => s.StructureId.ToString(),
                    s => s.Label ?? s.GeneratedLabel ?? s.CodeName
                );
        }

        // Each structure gauge names the guild, the structure, its label, and its type.
        string Of(CollectedMeasurement<int> m, params string[] tags)
        {
            var structure = (string)m.Tags[ServerMetrics.StructureTag]!;
            Assert.That(
                m.Tags[ServerMetrics.GuildTag],
                Is.EqualTo(WorkflowUploads.Guild.ToString())
            );
            Assert.That(m.Tags[ServerMetrics.LabelTag], Is.EqualTo(labels[structure]));
            return string.Join(
                ' ',
                [m.Tags[ServerMetrics.StructureTypeTag], .. tags.Select(t => m.Tags[t]), m.Value]
            );
        }
        List<string> Read(MetricCollector<int> collector, params string[] tags)
        {
            collector.RecordObservableInstruments();
            return [.. collector.GetMeasurementSnapshot().Select(m => Of(m, tags))];
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Read(supplies), Is.EqualTo(new[] { "MaintenanceTunnel 300" }));
            Assert.That(Read(nodes), Is.EqualTo(new[] { "SalvageField 5" }));
            // Each category has its gauge. The loose Maintenance Supplies of the tunnel have none,
            // and Main is not in the item crates with 0 crates.
            string[] stockpile = [ServerMetrics.StockpileTag, ServerMetrics.ItemTag];
            Assert.That(
                Read(itemCrates, stockpile),
                Is.EqualTo(new[] { "StorageFacility public RifleC 20" })
            );
            Assert.That(
                Read(vehicles, stockpile),
                Is.EqualTo(new[] { "StorageFacility public FlatbedTruck 1" })
            );
            Assert.That(
                Read(vehicleCrates, stockpile),
                Is.EqualTo(new[] { "StorageFacility Main TruckC 3" })
            );
            tech.RecordObservableInstruments();
            Assert.That(
                tech.GetMeasurementSnapshot()
                    .Select(m =>
                        $"{m.Tags[ServerMetrics.GuildTag]} "
                        + $"{m.Tags[ServerMetrics.StructureTypeTag]} "
                        + $"{m.Tags[ServerMetrics.TechTag]} {m.Value}"
                    ),
                Is.EquivalentTo(
                    new[]
                    {
                        $"{WorkflowUploads.Guild} FortBaseT1 Provisional Garrison 1",
                        $"{WorkflowUploads.Guild} FortBaseT1 Small Garrison 1",
                    }
                )
            );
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
                    Assert.That(m.Tags[ServerMetrics.WarTag], Is.EqualTo(142));
                    return $"{m.Tags[ServerMetrics.CategoryTag]} {m.Tags[ServerMetrics.ItemTag]} "
                        + $"{m.Tags[ServerMetrics.StageTag]} {m.Value}";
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
