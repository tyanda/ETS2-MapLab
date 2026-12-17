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
    public void RoutesBetweenRoadsThroughDirectedPrefabCurve()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 10, 0),
            new NavigationNode(3, 20, 0),
            new NavigationNode(4, 30, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(10, 1, 2, 10, "road", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(11, 3, 4, 20, "road", false, NavigationRoadDirection.ForwardOnly)
        };
        var prefabCurves = new[]
        {
            new NavigationPrefabConnector(
                PrefabUid: 100,
                CurveIndex: 7,
                FromPhysicalNodeUid: 2,
                ToPhysicalNodeUid: 3,
                FromPpdNodeIndex: 0,
                ToPpdNodeIndex: 1,
                FromLane: 0,
                ToLane: 0,
                LengthMeters: 15,
                Start: new MapPoint(10, 0),
                End: new MapPoint(20, 0))
        };

        var build = NavigationGraphCompiler.Build(nodes, roads, prefabCurves);
        var route = ShortestPathRouter.FindShortestRoute(
            build.Graph,
            new MapPoint(0, 0),
            new MapPoint(30, 0),
            maximumSnapDistanceMeters: 5);

        Assert.True(route.Found);
        Assert.Equal(45d, route.TotalDistanceMeters!.Value);
        Assert.Equal(1, build.IncludedPrefabConnectorCount);
        Assert.Equal(
            new[] { NavigationEdgeKind.Road, NavigationEdgeKind.PrefabCurve, NavigationEdgeKind.Road },
            route.Segments.Select(edge => edge.Kind));
        Assert.Equal(7, route.Segments[1].PrefabCurveIndex);
        Assert.Equal(100UL, route.Segments[1].PrefabUid);
        Assert.Equal(new MapPoint(10, 0), route.Segments[1].GeometryStart);
        Assert.Equal(new MapPoint(20, 0), route.Segments[1].GeometryEnd);
    }

    [Fact]
    public void PrefabCurveRemainsDirectedAndDoesNotInventReverseTravel()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 10, 0)
        };
        var prefabCurves = new[]
        {
            new NavigationPrefabConnector(
                100, 0, 1, 2, 0, 1, 0, 0, 10,
                new MapPoint(0, 0),
                new MapPoint(10, 0))
        };

        var graph = NavigationGraphCompiler.Build(
            nodes,
            Array.Empty<NavigationRoad>(),
            prefabCurves).Graph;

        var forward = ShortestPathRouter.FindShortestRoute(
            graph, new MapPoint(0, 0), new MapPoint(10, 0), 5);
        var reverse = ShortestPathRouter.FindShortestRoute(
            graph, new MapPoint(10, 0), new MapPoint(0, 0), 5);

        Assert.True(forward.Found);
        Assert.False(reverse.Found);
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
    [Fact]
    public void EveryInputRoadReceivesExactlyOneTerminalDisposition()
    {
        var nodes = new[]
        {
            new NavigationNode(1, 0, 0),
            new NavigationNode(2, 10, 0)
        };
        var roads = new[]
        {
            new NavigationRoad(1, 1, 2, 10, "included", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(2, 1, 2, 10, "gps_avoid", true, NavigationRoadDirection.Bidirectional),
            new NavigationRoad(3, 1, 2, 10, "unknown", false, NavigationRoadDirection.Unknown),
            new NavigationRoad(4, 1, 2, 10, "closed", false, NavigationRoadDirection.Closed),
            new NavigationRoad(5, null, 2, 10, "missing_endpoint", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(6, 1, 2, double.NaN, "invalid_length", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(7, 1, 1, 10, "self_loop", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(8, 1, 99, 10, "unresolved_endpoint", false, NavigationRoadDirection.ForwardOnly),
            new NavigationRoad(1, 1, 2, 10, "duplicate", false, NavigationRoadDirection.ForwardOnly)
        };

        var result = NavigationGraphCompiler.Build(nodes, roads);

        Assert.Equal(roads.Length, result.RoadDispositions.Count);
        Assert.Equal(roads.Length, result.RoadDispositionCounts.Values.Sum());
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.Included]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.ExcludedGpsAvoid]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.ExcludedUnknownDirection]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.Closed]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.MissingEndpoint]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.InvalidLength]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.SelfLoop]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.UnresolvedEndpoint]);
        Assert.Equal(1, result.RoadDispositionCounts[RoadDispositionReason.DuplicateRoadUid]);
    }

}
