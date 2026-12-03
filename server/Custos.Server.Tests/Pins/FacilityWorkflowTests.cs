using Custos.Server.Pins.Facilities;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Custos.Server.Tests.Pins.WorkflowUploads;

namespace Custos.Server.Tests.Pins;

/// <summary>The production of the assembly stations and the dry docks (issue #199).</summary>
public sealed class FacilityWorkflowTests
{
    private const short NavalWorks = 59;
    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);
    private static readonly DateTimeOffset T3 = T2.AddHours(1);

    /// <summary>The samples of issue #199: the item ID in the high byte, the progress in the low
    /// byte.</summary>
    [TestCase("FacilityVehicleFactory3", 0, 80, 0, "LargeShipBaseShip")]
    [TestCase("FacilityVehicleFactory3", 0, 2874, 11, "LargeShipLiquidShip")]
    [TestCase("FacilityVehicleFactory1", 0, 2916, 11, "SmallTrainLiquid")]
    [TestCase("FacilityVehicleFactory1", 0, 2050, 8, "SmallTrainMaterial")]
    [TestCase("FacilityVehicleFactory1", NavalWorks, 3428, 13, "ShipPart1")]
    [TestCase("FacilityVehicleFactory1", NavalWorks, 3684, 14, "ShipPart2")]
    [TestCase("FacilityVehicleFactory1", NavalWorks, 3875, 15, "ShipPart3")]
    [TestCase("FacilityVehicleFactory1", 55, 4964, 19, "HeavyTruckC")]
    [TestCase("FacilityVehicleFactory2", 60, 2110, 8, "TrainLRArtillery")]
    [TestCase("FacilityVehicleFactory1", 54, 13 << 8, 13, "TruckMultiC")]
    [TestCase("FacilityVehicleFactory1", 58, 15 << 8, 15, "RocketPartTop")]
    [TestCase("FacilityVehicleFactory2", 61, 9 << 8, 9, "BattleTankHeavyArtilleryC")]
    [TestCase("FacilityVehicleFactory2", 62, 5 << 8, 5, "AircraftFighterC")]
    public void Item_id_is_a_position_in_the_items_and_then_in_the_modification(
        string codeName,
        short modification,
        short production,
        int id,
        string item
    )
    {
        var content = new FacilityContent(production, modification);

        var version = FacilityVersions.Select(codeName, 142)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(content.ItemId, Is.EqualTo(id));
            Assert.That(content.Progress, Is.EqualTo(production & 0xFF));
            Assert.That(version.Item(modification, id)?.CodeName, Is.EqualTo(item));
        }
    }

    [Test]
    public void Id_after_the_items_of_an_unknown_modification_is_not_known()
    {
        var version = FacilityVersions.Select("FacilityVehicleFactory1", 142)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(version.Item(0, 13), Is.Null);
            Assert.That(version.Item(42, 13), Is.Null);
            Assert.That(version.Item(NavalWorks, 16), Is.Null);
            // The values of the large station are not values of the small station.
            Assert.That(version.Item(62, 13), Is.Null);
        }
    }

    [Test]
    public void Read_gives_the_raw_values_and_an_id_of_128_or_more_without_the_sign()
    {
        var content = new FacilityWorkflow(null!, null!).Read(
            Parse(Facility(T1, NavalWorks, unchecked((short)0xC832)))
        )!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(content.Modification, Is.EqualTo(NavalWorks));
            Assert.That(content.ItemId, Is.EqualTo(200));
            Assert.That(content.Progress, Is.EqualTo(50));
        }
    }

    [Test]
    public void Read_gives_nothing_without_detail_values()
    {
        var item = Parse(new Pinned("OriginHex", 0.25f, 0.75f, "FacilityVehicleFactory3", T1, []));

        Assert.That(new FacilityWorkflow(null!, null!).Read(item), Is.Null);
    }

    [Test]
    public async Task Upload_keeps_the_production_and_each_change_in_the_history()
    {
        using var factory = Factory();
        await UploadAsync(factory, Facility(T1, 0, 2050));
        await UploadAsync(factory, Facility(T2, 0, 2050));
        await UploadAsync(factory, Facility(T3, 0, 2074));

        await using var db = factory.CreateDb();
        var facility = await db.Facilities.SingleAsync();
        var changes = await db.FacilityChanges.OrderBy(c => c.ObservedAt).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(facility.Version, Is.EqualTo("small_assembly.1"));
            Assert.That(facility.Production, Is.EqualTo(2074));
            Assert.That(changes.Select(c => c.ObservedAt), Is.EqualTo(new[] { T1, T3 }));
            // The same content only moves last_seen_at.
            Assert.That(changes[0].LastSeenAt, Is.EqualTo(T2));
        }
    }

    [Test]
    public async Task Find_structures_shows_the_item_the_progress_and_the_finish()
    {
        using var factory = Factory();
        await UploadAsync(factory, Facility(T1, NavalWorks, 3875));

        var (production, legend) = await FindSectionAsync(factory, "production");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                production.GetProperty("version").GetString(),
                Is.EqualTo("small_assembly.1")
            );
            Assert.That(
                production.GetProperty("modification").GetString(),
                Is.EqualTo("Naval Works")
            );
            Assert.That(production.GetProperty("idle").GetBoolean(), Is.False);
            Assert.That(production.GetProperty("item_id").GetInt32(), Is.EqualTo(15));
            Assert.That(production.GetProperty("code_name").GetString(), Is.EqualTo("ShipPart3"));
            Assert.That(production.GetProperty("progress").GetInt32(), Is.EqualTo(35));
            // 65 % of the 43200 seconds of the turbine components.
            Assert.That(
                production.GetProperty("estimated_finish_at").GetDateTimeOffset(),
                Is.EqualTo(T1.AddSeconds(28080))
            );
            Assert.That(legend, Does.StartWith("code_name, name, and item_id give the item"));
        }
    }

    [Test]
    public async Task Find_structures_shows_an_idle_facility()
    {
        using var factory = Factory();
        await UploadAsync(factory, Facility(T1, 0, 0));

        var (production, _) = await FindSectionAsync(factory, "production");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(production.GetProperty("idle").GetBoolean(), Is.True);
            Assert.That(production.GetProperty("progress").GetInt32(), Is.Zero);
            Assert.That(
                production.TryGetProperty("code_name", out var codeName)
                    ? codeName.ValueKind
                    : default,
                Is.AnyOf(
                    System.Text.Json.JsonValueKind.Null,
                    System.Text.Json.JsonValueKind.Undefined
                )
            );
        }
    }

    private static Pinned Facility(DateTimeOffset seen, short modification, short production) =>
        new(
            "OriginHex",
            0.25f,
            0.75f,
            "FacilityVehicleFactory1",
            seen,
            [],
            DetailValues: (modification, production)
        );
}
