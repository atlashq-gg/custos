using Custos.Server.Events;
using Custos.Server.Pins.Tunnels;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The maintenance tunnels. The events need Docker for the broker.</summary>
public sealed class TunnelWorkflowTests
{
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    /// <summary>The default of a tunnel: all categories on, 100 m.</summary>
    private static readonly (short, short) Default = (-1, 10000);

    private Broker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => _broker = await Broker.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    /// <summary>The four tunnels of the in-game test of #166.</summary>
    [TestCase(-171, "Defenses,General,Mines,Liquid,Shippables")]
    [TestCase(-410, "Bunkers,General,Power,Liquid")]
    [TestCase(-392, "Facilities,Mines,Power,Liquid")]
    [TestCase(-128, "Foundations,Shippables")]
    [TestCase(-1, "Defenses,Bunkers,General,Facilities,Mines,Power,Liquid,Foundations,Shippables")]
    public void Set_bit_is_a_category_that_is_on(short mask, string on)
    {
        var version = TunnelVersions.Select("MaintenanceTunnel", 142)!;

        var filters = version.Filters(mask);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filters.On, Is.EqualTo(on.Split(',')));
            Assert.That(filters.On.Concat(filters.Off), Is.EquivalentTo(version.Categories));
        }
    }

    [Test]
    public void Read_gives_the_raw_filters_and_range()
    {
        var content = new TunnelWorkflow(null!, null!).Read(Parse(Tunnel(T1, (-171, 1023))));

        Assert.That(content, Is.EqualTo(new TunnelContent(-171, 1023, 0)));
    }

    [Test]
    public void Read_gives_nothing_without_detail_values()
    {
        var item = Parse(new Pinned("OriginHex", 0.25f, 0.75f, "MaintenanceTunnel", T1, []));

        Assert.That(new TunnelWorkflow(null!, null!).Read(item), Is.Null);
    }

    [Test]
    public async Task Upload_keeps_the_settings_and_a_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Tunnel(T1, Default));
        await UploadAsync(factory, Tunnel(T2, Default));
        await UploadAsync(factory, Tunnel(T3, (-128, 4000)));

        await using var db = factory.CreateDb();
        var tunnel = await db.Tunnels.SingleAsync();
        var changes = await db.TunnelChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tunnel.Version, Is.EqualTo("tunnel.1"));
            Assert.That((tunnel.FilterMask, tunnel.Range), Is.EqualTo(((short)-128, (short)4000)));
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_range_and_the_filters()
    {
        using var factory = Factory();
        await UploadAsync(factory, Tunnel(T1, (-128, 1023)));

        var (tunnel, legend) = await FindSectionAsync(factory, "tunnel");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(tunnel.GetProperty("version").GetString(), Is.EqualTo("tunnel.1"));
            Assert.That(tunnel.GetProperty("range_m").GetDecimal(), Is.EqualTo(10.23m));
            Assert.That(
                tunnel.GetProperty("filters_on").EnumerateArray().Select(f => f.GetString()),
                Is.EqualTo(new[] { "Foundations", "Shippables" })
            );
            Assert.That(tunnel.GetProperty("filters_off").GetArrayLength(), Is.EqualTo(7));
            Assert.That(legend, Does.StartWith("filters_on gives the categories"));
        }
    }

    [Test]
    public async Task Filter_or_range_change_gives_an_event_but_the_first_sighting_does_not()
    {
        using var factory = Factory(_broker.ConnectionString);
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Tunnel(T1, Default));
        // Bits 9 to 15 carry no setting.
        await UploadAsync(factory, Tunnel(T2, (0x01FF, 10000)));
        Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);

        await UploadAsync(factory, Tunnel(T3, (-128, 3050)));

        var received = await reader.NextAsync();
        var data = received.Body.GetProperty("data");
        using (Assert.EnterMultipleScope())
        {
            SpecSchemas.AssertEvent(received.Body);
            Assert.That(
                received.Subject,
                Is.EqualTo(EventPublisher.Subject($"{Guild}", TunnelWorkflow.Type))
            );
            Assert.That(
                data.GetProperty("message").GetProperty("text").GetString(),
                Does.EndWith(": configuration changed; range adjusted from 100m to 30.5m")
            );
            Assert.That(
                data.GetProperty("message").GetProperty("reference").GetString(),
                Does.StartWith("tunnel:")
            );
            Assert.That(
                data.GetProperty("message").GetProperty("kind").GetString(),
                Is.EqualTo(EventMessage.AlertKind)
            );
            Assert.That(data.GetProperty("range_m").GetDecimal(), Is.EqualTo(30.5m));
            Assert.That(data.GetProperty("previous_range_m").GetDecimal(), Is.EqualTo(100m));
            Assert.That(data.GetProperty("filters_on").GetArrayLength(), Is.EqualTo(2));
            Assert.That(data.GetProperty("version").GetString(), Is.EqualTo("tunnel.1"));
            Assert.That(data.GetProperty("war").GetInt32(), Is.EqualTo(142));
        }

        await UploadAsync(factory, Tunnel(T3.AddHours(1), (-128, 4000)));

        Assert.That(
            (await reader.NextAsync())
                .Body.GetProperty("data")
                .GetProperty("message")
                .GetProperty("text")
                .GetString(),
            Does.EndWith(": range adjusted from 30.5m to 40m")
        );
    }

    [Test]
    public async Task Supplies_change_gives_a_history_row_but_no_event()
    {
        using var factory = Factory(_broker.ConnectionString);
        await UploadAsync(factory, Tunnel(T1, Default, supplies: 300));
        await using var reader = await _broker.ReadAsync();
        await UploadAsync(factory, Tunnel(T2, Default, supplies: 250));

        await using var db = factory.CreateDb();
        var changes = await db.TunnelChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        var (tunnel, _) = await FindSectionAsync(factory, "tunnel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(changes.Select(c => c.Supplies), Is.EqualTo(new int?[] { 300, 250 }));
            Assert.That(tunnel.GetProperty("supplies").GetInt32(), Is.EqualTo(250));
            // The stockpile workflow publishes the change, but the tunnel workflow does not.
            Assert.That(
                (await reader.NextAsync()).Subject,
                Is.Not.EqualTo(EventPublisher.Subject($"{Guild}", TunnelWorkflow.Type))
            );
            Assert.That(await reader.AnyWithinAsync(TimeSpan.FromSeconds(2)), Is.False);
        }
    }

    private static Pinned Tunnel(DateTimeOffset seen, (short, short) values, short supplies = 0) =>
        new(
            "OriginHex",
            0.25f,
            0.75f,
            "MaintenanceTunnel",
            seen,
            supplies == 0 ? [] : [("Items", TunnelWorkflow.Supplies, supplies)],
            DetailValues: values
        );
}
