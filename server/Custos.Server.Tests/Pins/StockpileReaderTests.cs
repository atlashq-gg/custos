using Custos.Server.MapData;
using Custos.Server.Pins.Stockpiles;
using Custos.Server.Tests.Infrastructure;

namespace Custos.Server.Tests.Pins;

public sealed class StockpileReaderTests
{
    private static readonly DateTimeOffset LastUpdated = new(
        2026,
        11,
        17,
        14,
        3,
        15,
        TimeSpan.Zero
    );

    [Test]
    public void Reads_the_public_stockpile_then_the_reserve_stockpiles()
    {
        var details = Details(
            new Pinned(
                "OriginHex",
                0,
                0,
                "StorageFacility",
                LastUpdated,
                [("ItemCrates", "RifleC", 20), ("Vehicles", "TruckC", 3)],
                [("ÅSGARD", [("Structures", "MaterialPlatform", 1)])]
            )
        );

        var stockpiles = StockpileReader.Stockpiles(details);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stockpiles.Select(s => s.Name), Is.EqualTo(new[] { null, "ÅSGARD" }));
            Assert.That(
                stockpiles[0].Entries,
                Is.EqualTo(
                    new[]
                    {
                        new StockpileEntryContent("item_crate", "RifleC", 20),
                        new StockpileEntryContent("vehicle", "TruckC", 3),
                    }
                )
            );
            Assert.That(
                stockpiles[1].Entries.Single(),
                Is.EqualTo(new StockpileEntryContent("structure", "MaterialPlatform", 1))
            );
        }
    }

    [Test]
    public void Sums_two_entries_with_the_same_code_name()
    {
        var details = Details(
            new Pinned(
                "OriginHex",
                0,
                0,
                "Seaport",
                LastUpdated,
                [("Items", "Water", 5), ("Items", "Water", 7)]
            )
        );

        Assert.That(
            StockpileReader.Stockpiles(details)[0].Entries.Single().Quantity,
            Is.EqualTo(12)
        );
    }

    private static System.Text.Json.Nodes.JsonObject Details(Pinned pin) =>
        MapDataFile.Parse(MapDataWriter.File(pin)).Single().Details;
}
