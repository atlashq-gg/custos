using Custos.Server.MapData;
using Custos.Server.Tests.Infrastructure;

namespace Custos.Server.Tests;

public sealed class MapDataFileTests
{
    private static readonly DateTimeOffset LastUpdated = new(
        2026,
        11,
        17,
        14,
        3,
        15,
        243,
        TimeSpan.Zero
    );

    [Test]
    public void Parses_the_identity_of_a_pin_and_keeps_all_detail_members()
    {
        var file = MapDataWriter.File(
            new Pinned(
                "OriginHex",
                0.30871195f,
                0.7751747f,
                "StorageFacility",
                LastUpdated,
                [("ItemCrates", "RifleC", 20)],
                WithInitial: true
            )
        );

        var item = MapDataFile.Parse(file).Single();

        string[] members =
        [
            "Flags",
            "StockpileInfo",
            "ReserveStockpileInfoList",
            "RefineryStorages",
        ];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(item.Region, Is.EqualTo("OriginHex"));
            Assert.That(item.X, Is.EqualTo(0.30871195f));
            Assert.That(item.Y, Is.EqualTo(0.7751747f));
            Assert.That(item.CodeName, Is.EqualTo("StorageFacility"));
            Assert.That(item.LastUpdated, Is.EqualTo(LastUpdated));
            Assert.That(item.RenderState, Is.EqualTo("EMapItemRenderState::Visible"));
            Assert.That(item.Details.Select(m => m.Key), Is.EqualTo(members));
            Assert.That(item.InitialDetails!.Select(m => m.Key), Is.EqualTo(members));
        }
    }

    [Test]
    public void Pins_of_a_warden_player_are_in_their_own_array()
    {
        var file = MapDataWriter.FileOf(
            "PinnedMapToolTipsW",
            new Pinned("RedRiverHex", 0, 0, "FacilityVehicleFactory2", LastUpdated, [])
        );

        var item = MapDataFile.Parse(file).Single();

        Assert.That(item.CodeName, Is.EqualTo("FacilityVehicleFactory2"));
    }

    [Test]
    public void Pin_without_initial_details_has_none()
    {
        var file = MapDataWriter.File(
            new Pinned("OriginHex", 0, 0, "Seaport", LastUpdated, [("Items", "Water", 5)])
        );

        var item = MapDataFile.Parse(file).Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(item.InitialDetails, Is.Null);
            Assert.That(item.RenderState, Is.Null);
        }
    }

    [Test]
    public void Skips_a_property_of_an_unknown_type()
    {
        var file = MapDataWriter.File(
            "/Script/War.PlayerMapDataSaveGame",
            MapDataWriter.Properties(
                MapDataWriter.Property("Future", "TextProperty", [], [1, 2, 3, 4, 5]),
                MapDataWriter.StructArray("PinnedMapToolTipsC", "PinnedMapToolTipSaveData", [])
            )
        );

        Assert.That(MapDataFile.Parse(file), Is.Empty);
    }

    [Test]
    public void File_that_ends_too_early_is_a_format_error()
    {
        var file = MapDataWriter.File(
            new Pinned("OriginHex", 0, 0, "Seaport", LastUpdated, [("Items", "Water", 5)])
        );

        Assert.Throws<GvasFormatException>(() =>
            MapDataFile.Parse(file.AsMemory(0, file.Length / 2))
        );
    }

    [Test]
    public void Save_file_of_another_class_is_a_format_error()
    {
        var file = MapDataWriter.File("/Script/War.PlayerSaveGame", MapDataWriter.Properties());

        Assert.Throws<GvasFormatException>(() => MapDataFile.Parse(file));
    }
}
