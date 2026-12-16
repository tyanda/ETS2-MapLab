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
            new NavigationRoad(10, 1, 3, 10, "direct", false, NavigationRoadDirection.Bidirectional),
            new NavigationRoad(11, 1, 2, 4, "branch", false, NavigationRoadDirection.Bidirectional),
            new NavigationRoad(12, 2, 3, 4, "branch", false, NavigationRoadDirection.Bidirectional)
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
    public void OneWayRoadDoesNotCreateAnInventedReverseArc()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "one_way", false, NavigationRoadDirection.ForwardOnly)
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
    public void BidirectionalRoadCreatesBothTravelArcs()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "two_way", false, NavigationRoadDirection.Bidirectional)
        };

        var build = NavigationGraphCompiler.Build(nodes, roads);

        Assert.Equal(1, build.IncludedRoadCount);
        Assert.Equal(2, build.DirectedEdgeCount);
        Assert.Contains(build.Graph.Edges, edge => edge.FromNodeUid == 1 && edge.ToNodeUid == 2 && !edge.IsReverse);
        Assert.Contains(build.Graph.Edges, edge => edge.FromNodeUid == 2 && edge.ToNodeUid == 1 && edge.IsReverse);

        var reverse = ShortestPathRouter.FindShortestRoute(
            build.Graph,
            new MapPoint(100, 0),
            new MapPoint(0, 0),
            maximumSnapDistanceMeters: 10);

        Assert.True(reverse.Found);
        Assert.True(reverse.Segments[0].IsReverse);
    }

    [Fact]
    public void ReverseOnlyRoadCreatesOnlyTheReverseArc()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "reverse_only", false, NavigationRoadDirection.ReverseOnly)
        };

        var graph = NavigationGraphCompiler.Build(nodes, roads).Graph;

        Assert.Single(graph.Edges);
        Assert.Equal(2UL, graph.Edges[0].FromNodeUid);
        Assert.Equal(1UL, graph.Edges[0].ToNodeUid);
        Assert.True(graph.Edges[0].IsReverse);
    }

    [Fact]
    public void UnknownDirectionIsNotSilentlyTreatedAsTwoWay()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 100, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 100, "unknown", false)
        };

        var result = NavigationGraphCompiler.Build(nodes, roads);

        Assert.Empty(result.Graph.Edges);
        Assert.Equal(1, result.ExcludedUnknownDirectionRoadCount);
        Assert.Equal("unknown_road_direction", result.DiagnosticSamples[0].Code);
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
            new NavigationRoad(10, 1, 3, 1, "gps_avoid", true, NavigationRoadDirection.Bidirectional),
            new NavigationRoad(11, 1, 2, 60, "normal", false, NavigationRoadDirection.Bidirectional),
            new NavigationRoad(12, 2, 3, 60, "normal", false, NavigationRoadDirection.Bidirectional)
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
            new NavigationRoad(10, 1, 2, 100, "road", false, NavigationRoadDirection.ForwardOnly)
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
            new NavigationRoad(10, 1, 2, double.NaN, "invalid", false, NavigationRoadDirection.ForwardOnly)
        };

        var result = NavigationGraphCompiler.Build(nodes, roads);

        Assert.Empty(result.Graph.Edges);
        Assert.Equal(1, result.DiagnosticCount);
        Assert.Equal("invalid_road_length", result.DiagnosticSamples[0].Code);
    }
}
