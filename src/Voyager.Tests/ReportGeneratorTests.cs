using Data.Models;
using Voyager;
using Xunit;

namespace Voyager.Tests;

public class ReportGeneratorTests
{
    [Fact]
    public void CountBeltClusters_CountsBeltClusterBodies()
    {
        var json = """
        [
          { "bodyType": "Star" },
          { "BodyType": "BeltCluster" },
          { "type": "BeltCluster" },
          { "Type": "beltcluster" },
          { "BodyType": "Planet" }
        ]
        """;

        Assert.Equal(3, ReportGenerator.CountBeltClusters(json));
    }

    [Fact]
    public void CountAsteroidClusterExits_CountsOnlyAsteroidClusterEvents()
    {
        var exits = new[]
        {
            new SupercruiseExit { BodyType = "AsteroidCluster" },
            new SupercruiseExit { BodyType = "Planet" },
            new SupercruiseExit { BodyType = "AsteroidCluster" },
            new SupercruiseExit { BodyType = "Star" }
        }.AsQueryable();

        Assert.Equal(2, ReportGenerator.CountAsteroidClusterExits(exits));
    }

    [Fact]
    public void CountNotableStellarPhenomenaSystems_CountsUniqueSystemsFromFssSignals()
    {
        var signals = new[]
        {
            new FSSSignalDiscovered { SystemAddress = 110630168830961, SignalName_Localised = "Notable stellar phenomena" },
            new FSSSignalDiscovered { SystemAddress = 110630168830961, SignalName = "$Fixed_Event_Life_Cloud;" },
            new FSSSignalDiscovered { SystemAddress = 123, SignalName_Localised = "Human signal" },
            new FSSSignalDiscovered { SystemAddress = null, SignalName_Localised = "Notable stellar phenomena" }
        }.AsQueryable();

        Assert.Equal(1, ReportGenerator.CountNotableStellarPhenomenaSystems(signals));
    }

    [Fact]
    public void BuildNotableStellarPhenomenaRows_UsesSystemAddressForSpanshLinkAndDeduplicatesSystems()
    {
        var signals = new[]
        {
            new FSSSignalDiscovered { SystemAddress = 110630168830961, SignalName_Localised = "Notable stellar phenomena" },
            new FSSSignalDiscovered { SystemAddress = 110630168830961, SignalName = "$Fixed_Event_Life_Cloud;" }
        }.AsQueryable();
        var jumps = new[]
        {
            new FSDJump { SystemAddress = 110630168830961, StarSystem = "KK Orionis" },
            new FSDJump { SystemAddress = 110630168830961, StarSystem = "KK Orionis" }
        }.AsQueryable();
        var orionSystems = new[] { new EDSystemName { Name = "KK Orionis" } }.AsQueryable();

        var rows = ReportGenerator.BuildNotableStellarPhenomenaRows(signals, jumps, orionSystems);

        Assert.Equal(1, rows.Split("<tr>").Length - 1);
        Assert.Contains("https://www.spansh.co.uk/system/110630168830961", rows);
        Assert.Contains(">KK Orionis</a>", rows);
    }
}
