namespace ETS2.Navigator.Routing;

public readonly record struct MapPoint(double X, double Z);

public sealed record NavigationNode(ulong Uid, double X, double Z);

public enum NavigationRoadDirection
{
    Unknown = 0,
    ForwardOnly = 1,
    ReverseOnly = 2,
    Bidirectional = 3,
    Closed = 4
}

public sealed record NavigationRoad(
    ulong Uid,
    ulong? BackwardNodeUid,
    ulong? ForwardNodeUid,
    double LengthMeters,
    string RoadType,
    bool GpsAvoid,
    NavigationRoadDirection Direction = NavigationRoadDirection.Unknown);

public enum NavigationEdgeKind
{
    Road = 0,
    PrefabCurve = 1
}

public sealed record NavigationPrefabConnector(
    ulong PrefabUid,
    int CurveIndex,
    ulong FromPhysicalNodeUid,
    ulong ToPhysicalNodeUid,
    int FromPpdNodeIndex,
    int ToPpdNodeIndex,
    byte FromLane,
    byte ToLane,
    double LengthMeters,
    MapPoint Start,
    MapPoint End);

public sealed record NavigationEdge(
    ulong RoadUid,
    ulong FromNodeUid,
    ulong ToNodeUid,
    double LengthMeters,
    string RoadType,
    bool IsReverse = false,
    NavigationEdgeKind Kind = NavigationEdgeKind.Road,
    ulong? PrefabUid = null,
    int? PrefabCurveIndex = null,
    byte? FromLane = null,
    byte? ToLane = null,
    MapPoint? GeometryStart = null,
    MapPoint? GeometryEnd = null);

public sealed record GraphBuildDiagnostic(
    string Code,
    string Message,
    ulong? RoadUid = null);

public enum RoadDispositionReason
{
    Included = 0,
    ExcludedGpsAvoid = 1,
    ExcludedUnknownDirection = 2,
    Closed = 3,
    DuplicateRoadUid = 4,
    MissingEndpoint = 5,
    InvalidLength = 6,
    SelfLoop = 7,
    UnresolvedEndpoint = 8,
    InvalidDirection = 9
}

public sealed record RoadDisposition(
    ulong RoadUid,
    RoadDispositionReason Reason,
    NavigationRoadDirection Direction);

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
    int ExcludedUnknownDirectionRoadCount,
    int ClosedRoadCount,
    int DiagnosticCount,
    IReadOnlyList<GraphBuildDiagnostic> DiagnosticSamples)
{
    public int DirectedEdgeCount => Graph.Edges.Count;

    public int IncludedPrefabConnectorCount { get; init; }

    public IReadOnlyList<RoadDisposition> RoadDispositions { get; init; } =
        Array.Empty<RoadDisposition>();

    public IReadOnlyDictionary<RoadDispositionReason, int> RoadDispositionCounts { get; init; } =
        new Dictionary<RoadDispositionReason, int>();
}
