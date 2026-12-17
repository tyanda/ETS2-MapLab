using ETS2.Navigator.TruckLibProbe.Diagnostics;
using Xunit;

namespace ETS2.Navigator.Routing.Tests;

public sealed class ArchiveClusterAndRoadLookTests
{
    [Fact]
    public void ClusterParser_AcceptsFourExplicitSectors()
    {
        string[] args =
        [
            @"C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2",
            "1", "-15", "2", "-15", "1", "-14", "2", "-14"
        ];

        var success = ArchiveClusterRequestParser.TryParse(
            args, out var gameDirectory, out var coordinates, out var error);

        Assert.True(success, error);
        Assert.Equal(args[0], gameDirectory);
        Assert.Equal(new[] { (1, -15), (2, -15), (1, -14), (2, -14) }, coordinates);
    }

    [Fact]
    public void ClusterParser_RejectsIncompleteCoordinatePair()
    {
        var success = ArchiveClusterRequestParser.TryParse(
            new[] { @"C:\ETS2", "1", "-15", "2" },
            out _, out _, out _);

        Assert.False(success);
    }

    [Fact]
    public void ClusterParser_RejectsDuplicateSector()
    {
        var success = ArchiveClusterRequestParser.TryParse(
            new[] { @"C:\ETS2", "1", "-15", "1", "-15" },
            out _, out _, out _);

        Assert.False(success);
    }

    [Theory]
    [InlineData("ger1", "road.ger1")]
    [InlineData("ger_1", "road.ger_1")]
    [InlineData("road.ger1", "road.ger1")]
    public void RoadLookName_AddsOnlyMissingPrefix(string input, string expected)
    {
        Assert.Equal(expected, RoadLookUnitName.ToUnitName(input));
    }
}
