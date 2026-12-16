namespace ETS2.Navigator.Routing;

public readonly record struct MapPoint(double X, double Z);

public sealed record NavigationNode(ulong Uid, double X, double Z);

public sealed record NavigationRoad(
    ulong Uid,
    ulong? BackwardNodeUid,
    ulong? ForwardNodeUid,
    double LengthMeters,
    string RoadType,
    bool GpsAvoid);

public sealed record NavigationEdge(
    ulong RoadUid,
    ulong FromNodeUid,
    ulong ToNodeUid,
    double LengthMeters,
    string RoadType);

public sealed record GraphBuildDiagnostic(
    string Code,
    string Message,
    ulong? RoadUid = null);

public sealed class NavigationGraph
{
    internal NavigationGraph(
        IReadOnlyDictionary<ulong, NavigationNode> nodes,
        IReadOnlyDictionary<ulong, IReadOnlyList<NavigationEdge>> outgoing,
        IReadOnlyList<NavigationEdge> edges,
        IReadOnlyCollection<ulong> startNodeUids,
        IReadOnlyCollection<ulong> destinationNodeUids,
        double heuristicScale)
    {
        Nodes = nodes;
        Outgoing = outgoing;
        Edges = edges;
        StartNodeUids = startNodeUids;
        DestinationNodeUids = destinationNodeUids;
        HeuristicScale = heuristicScale;
    }

    public IReadOnlyDictionary<ulong, NavigationNode> Nodes { get; }

    public IReadOnlyDictionary<ulong, IReadOnlyList<NavigationEdge>> Outgoing { get; }

    public IReadOnlyList<NavigationEdge> Edges { get; }

    public IReadOnlyCollection<ulong> StartNodeUids { get; }

    public IReadOnlyCollection<ulong> DestinationNodeUids { get; }

    internal double HeuristicScale { get; }
}

public sealed record NavigationGraphBuildResult(
    NavigationGraph Graph,
    int InputRoadCount,
    int IncludedRoadCount,
    int ExcludedGpsAvoidRoadCount,
    int DiagnosticCount,
    IReadOnlyList<GraphBuildDiagnostic> DiagnosticSamples);
