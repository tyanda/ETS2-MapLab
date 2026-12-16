namespace ETS2.Navigator.Routing;

public sealed record RouteSnap(
    ulong NodeUid,
    double X,
    double Z,
    double DistanceMeters);

public sealed record ShortestRouteResult(
    bool Found,
    string? FailureReason,
    RouteSnap? StartSnap,
    RouteSnap? DestinationSnap,
    double? TotalDistanceMeters,
    IReadOnlyList<NavigationEdge> Segments,
    IReadOnlyList<NavigationNode> PathNodes,
    int ExpandedNodeCount);

public static class ShortestPathRouter
{
    private const double CostTolerance = 1e-9;

    public static ShortestRouteResult FindShortestRoute(
        NavigationGraph graph,
        MapPoint start,
        MapPoint destination,
        double maximumSnapDistanceMeters = 250)
    {
        ArgumentNullException.ThrowIfNull(graph);

        if (!double.IsFinite(start.X) || !double.IsFinite(start.Z)
            || !double.IsFinite(destination.X) || !double.IsFinite(destination.Z))
        {
            throw new ArgumentOutOfRangeException(
                nameof(start),
                "Route coordinates must be finite values.");
        }

        if (!double.IsFinite(maximumSnapDistanceMeters)
            || maximumSnapDistanceMeters <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumSnapDistanceMeters),
                "Maximum snap distance must be a positive finite value.");
        }

        var startSnap = FindNearestNode(graph, start, graph.StartNodeUids);
        if (startSnap is null)
        {
            return Failure("The graph has no usable start nodes.", null, null, 0);
        }

        var destinationSnap = FindNearestNode(
            graph,
            destination,
            graph.DestinationNodeUids);

        if (destinationSnap is null)
        {
            return Failure(
                "The graph has no usable destination nodes.",
                startSnap,
                null,
                0);
        }

        if (startSnap.DistanceMeters > maximumSnapDistanceMeters)
        {
            return Failure(
                $"Nearest start Node is {startSnap.DistanceMeters:F1} m away, " +
                $"beyond the {maximumSnapDistanceMeters:F1} m snap limit.",
                startSnap,
                destinationSnap,
                0);
        }

        if (destinationSnap.DistanceMeters > maximumSnapDistanceMeters)
        {
            return Failure(
                $"Nearest destination Node is {destinationSnap.DistanceMeters:F1} m away, " +
                $"beyond the {maximumSnapDistanceMeters:F1} m snap limit.",
                startSnap,
                destinationSnap,
                0);
        }

        var startUid = startSnap.NodeUid;
        var destinationUid = destinationSnap.NodeUid;

        if (startUid == destinationUid)
        {
            return new ShortestRouteResult(
                true,
                null,
                startSnap,
                destinationSnap,
                0,
                Array.Empty<NavigationEdge>(),
                new[] { graph.Nodes[startUid] },
                0);
        }

        var bestCosts = new Dictionary<ulong, double>
        {
            [startUid] = 0
        };
        var previousEdges = new Dictionary<ulong, NavigationEdge>();

        var queue = new PriorityQueue<
            (ulong NodeUid, double Cost),
            (double Priority, long Sequence)>();

        long sequence = 0;
        queue.Enqueue(
            (startUid, 0),
            (Heuristic(graph, startUid, destinationUid), sequence++));

        int expanded = 0;

        while (queue.TryDequeue(out var current, out _))
        {
            if (!bestCosts.TryGetValue(current.NodeUid, out var knownCost)
                || current.Cost > knownCost + CostTolerance)
            {
                continue;
            }

            expanded++;

            if (current.NodeUid == destinationUid)
            {
                break;
            }

            if (!graph.Outgoing.TryGetValue(current.NodeUid, out var outgoing))
            {
                continue;
            }

            foreach (var edge in outgoing)
            {
                var candidateCost = current.Cost + edge.LengthMeters;

                if (bestCosts.TryGetValue(edge.ToNodeUid, out var existingCost)
                    && candidateCost >= existingCost - CostTolerance)
                {
                    continue;
                }

                bestCosts[edge.ToNodeUid] = candidateCost;
                previousEdges[edge.ToNodeUid] = edge;

                var priority = candidateCost
                    + Heuristic(graph, edge.ToNodeUid, destinationUid);

                queue.Enqueue(
                    (edge.ToNodeUid, candidateCost),
                    (priority, sequence++));
            }
        }

        if (!bestCosts.TryGetValue(destinationUid, out var totalDistance))
        {
            return Failure(
                "No directed route connects the snapped start and destination Nodes.",
                startSnap,
                destinationSnap,
                expanded);
        }

        var reversedSegments = new List<NavigationEdge>();
        var cursor = destinationUid;

        while (cursor != startUid)
        {
            if (!previousEdges.TryGetValue(cursor, out var edge))
            {
                return Failure(
                    "Route reconstruction failed because a predecessor edge is missing.",
                    startSnap,
                    destinationSnap,
                    expanded);
            }

            reversedSegments.Add(edge);
            cursor = edge.FromNodeUid;

            if (reversedSegments.Count > graph.Nodes.Count)
            {
                return Failure(
                    "Route reconstruction stopped because a predecessor cycle was detected.",
                    startSnap,
                    destinationSnap,
                    expanded);
            }
        }

        reversedSegments.Reverse();

        var pathNodes = new List<NavigationNode>(reversedSegments.Count + 1)
        {
            graph.Nodes[startUid]
        };

        pathNodes.AddRange(
            reversedSegments.Select(segment => graph.Nodes[segment.ToNodeUid]));

        return new ShortestRouteResult(
            true,
            null,
            startSnap,
            destinationSnap,
            totalDistance,
            reversedSegments,
            pathNodes,
            expanded);
    }

    private static RouteSnap? FindNearestNode(
        NavigationGraph graph,
        MapPoint point,
        IEnumerable<ulong> candidateUids)
    {
        NavigationNode? nearest = null;
        double bestSquaredDistance = double.PositiveInfinity;

        foreach (var uid in candidateUids)
        {
            if (!graph.Nodes.TryGetValue(uid, out var node))
            {
                continue;
            }

            var dx = node.X - point.X;
            var dz = node.Z - point.Z;
            var squaredDistance = dx * dx + dz * dz;

            if (squaredDistance < bestSquaredDistance - CostTolerance
                || (Math.Abs(squaredDistance - bestSquaredDistance) <= CostTolerance
                    && (nearest is null || node.Uid < nearest.Uid)))
            {
                nearest = node;
                bestSquaredDistance = squaredDistance;
            }
        }

        return nearest is null
            ? null
            : new RouteSnap(
                nearest.Uid,
                nearest.X,
                nearest.Z,
                Math.Sqrt(bestSquaredDistance));
    }

    private static double Heuristic(
        NavigationGraph graph,
        ulong fromUid,
        ulong destinationUid)
    {
        var from = graph.Nodes[fromUid];
        var destination = graph.Nodes[destinationUid];
        var dx = destination.X - from.X;
        var dz = destination.Z - from.Z;

        return Math.Sqrt(dx * dx + dz * dz) * graph.HeuristicScale;
    }

    private static ShortestRouteResult Failure(
        string reason,
        RouteSnap? startSnap,
        RouteSnap? destinationSnap,
        int expanded)
    {
        return new ShortestRouteResult(
            false,
            reason,
            startSnap,
            destinationSnap,
            null,
            Array.Empty<NavigationEdge>(),
            Array.Empty<NavigationNode>(),
            expanded);
    }
}
