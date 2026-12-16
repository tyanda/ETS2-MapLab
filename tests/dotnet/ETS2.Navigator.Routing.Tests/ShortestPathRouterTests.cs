using Xunit;
using ETS2.Navigator.Routing;

namespace ETS2.Navigator.Routing.Tests;

public sealed class ShortestPathRouterTests
{
    [Fact]
    public void FindsTheMinimumDistanceDirectedRoute()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 1, 1),
            new NavigationNode(3, 2, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 3, 10, "direct", false),
            new NavigationRoad(11, 1, 2, 4, "branch", false),
            new NavigationRoad(12, 2, 3, 4, "branch", false)
        };

        var graph = NavigationGraphCompiler.Build(nodes, roads).Graph;
        var route = ShortestPathRouter.FindShortestRoute(
            graph,
            new MapPoint(0, 0),
            new MapPoint(2, 0));

        Assert.True(route.Found);
        Assert.Equal(8d, route.TotalDistanceMeters!.Value);
        Assert.Equal(new ulong[] { 11, 12 }, route.Segments.Select(edge => edge.RoadUid));
        Assert.Equal(new ulong[] { 1, 2, 3 }, route.PathNodes.Select(node => node.Uid));
    }

    [Fact]
    public void DoesNotInventReverseRoadDirection()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "one_way", false)
        };

        var graph = NavigationGraphCompiler.Build(nodes, roads).Graph;

        var forward = ShortestPathRouter.FindShortestRoute(
            graph,
            new MapPoint(0, 0),
            new MapPoint(100, 0),
            maximumSnapDistanceMeters: 10);
        var reverse = ShortestPathRouter.FindShortestRoute(
            graph,
            new MapPoint(100, 0),
            new MapPoint(0, 0),
            maximumSnapDistanceMeters: 10);

        Assert.True(forward.Found);
        Assert.False(reverse.Found);
    }

    [Fact]
    public void AvoidsGpsAvoidRoadsUnlessExplicitlyIncluded()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 50, 20),
            new NavigationNode(3, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 3, 1, "gps_avoid", true),
            new NavigationRoad(11, 1, 2, 60, "normal", false),
            new NavigationRoad(12, 2, 3, 60, "normal", false)
        };

        var defaultBuild = NavigationGraphCompiler.Build(nodes, roads);
        var defaultRoute = ShortestPathRouter.FindShortestRoute(
            defaultBuild.Graph,
            new MapPoint(0, 0),
            new MapPoint(100, 0));

        var inclusiveBuild = NavigationGraphCompiler.Build(
            nodes,
            roads,
            includeGpsAvoidRoads: true);
        var inclusiveRoute = ShortestPathRouter.FindShortestRoute(
            inclusiveBuild.Graph,
            new MapPoint(0, 0),
            new MapPoint(100, 0));

        Assert.Equal(1, defaultBuild.ExcludedGpsAvoidRoadCount);
        Assert.Equal(120d, defaultRoute.TotalDistanceMeters!.Value);
        Assert.Equal(1d, inclusiveRoute.TotalDistanceMeters!.Value);
    }

    [Fact]
    public void RejectsCoordinatesOutsideSnapLimit()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "road", false)
        };

        var graph = NavigationGraphCompiler.Build(nodes, roads).Graph;
        var route = ShortestPathRouter.FindShortestRoute(
            graph,
            new MapPoint(500, 500),
            new MapPoint(100, 0),
            maximumSnapDistanceMeters: 250);

        Assert.False(route.Found);
        Assert.Contains("snap limit", route.FailureReason!);
    }

    [Fact]
    public void SkipsInvalidRoadLengthsAndReportsThem()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 10, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, double.NaN, "invalid", false)
        };

        var result = NavigationGraphCompiler.Build(nodes, roads);

        Assert.Empty(result.Graph.Edges);
        Assert.Equal(1, result.DiagnosticCount);
        Assert.Equal("invalid_road_length", result.DiagnosticSamples[0].Code);
    }
}
