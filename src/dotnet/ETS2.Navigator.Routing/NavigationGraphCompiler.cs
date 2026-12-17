namespace ETS2.Navigator.Routing;

public static class NavigationGraphCompiler
{
    private const int MaximumDiagnosticSamples = 100;
    private const double CoordinateEpsilon = 1e-6;

    public static NavigationGraphBuildResult Build(
        IEnumerable<NavigationNode> sourceNodes,
        IEnumerable<NavigationRoad> sourceRoads,
        bool includeGpsAvoidRoads = false)
    {
        return Build(
            sourceNodes,
            sourceRoads,
            Array.Empty<NavigationPrefabConnector>(),
            includeGpsAvoidRoads);
    }

    public static NavigationGraphBuildResult Build(
        IEnumerable<NavigationNode> sourceNodes,
        IEnumerable<NavigationRoad> sourceRoads,
        IEnumerable<NavigationPrefabConnector> sourcePrefabConnectors,
        bool includeGpsAvoidRoads = false)
    {
        ArgumentNullException.ThrowIfNull(sourceNodes);
        ArgumentNullException.ThrowIfNull(sourceRoads);
        ArgumentNullException.ThrowIfNull(sourcePrefabConnectors);

        var diagnostics = new List<GraphBuildDiagnostic>(MaximumDiagnosticSamples);
        int diagnosticCount = 0;

        void AddDiagnostic(string code, string message, ulong? roadUid = null)
        {
            diagnosticCount++;
            if (diagnostics.Count < MaximumDiagnosticSamples)
            {
                diagnostics.Add(new GraphBuildDiagnostic(code, message, roadUid));
            }
        }

        var nodes = new Dictionary<ulong, NavigationNode>();
        foreach (var node in sourceNodes)
        {
            if (!double.IsFinite(node.X) || !double.IsFinite(node.Z))
            {
                AddDiagnostic(
                    "invalid_node_coordinate",
                    $"Node 0x{node.Uid:X16} has a non-finite world coordinate.");
                continue;
            }

            if (!nodes.TryAdd(node.Uid, node))
            {
                AddDiagnostic(
                    "duplicate_node_uid",
                    $"Node UID 0x{node.Uid:X16} occurs more than once.");
            }
        }

        var inputRoads = sourceRoads.ToArray();
        var inputPrefabConnectors = sourcePrefabConnectors.ToArray();
        var edges = new List<NavigationEdge>((inputRoads.Length * 2) + inputPrefabConnectors.Length);
        var seenRoadUids = new HashSet<ulong>();
        var roadDispositions = new List<RoadDisposition>(inputRoads.Length);
        int excludedGpsAvoid = 0;
        int excludedUnknownDirection = 0;
        int closedRoads = 0;
        int includedRoads = 0;

        foreach (var road in inputRoads.OrderBy(item => item.Uid))
        {
            if (!seenRoadUids.Add(road.Uid))
            {
                AddDiagnostic(
                    "duplicate_road_uid",
                    $"Road UID 0x{road.Uid:X16} occurs more than once.",
                    road.Uid);
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.DuplicateRoadUid, road.Direction));
                continue;
            }

            if (road.GpsAvoid && !includeGpsAvoidRoads)
            {
                excludedGpsAvoid++;
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.ExcludedGpsAvoid, road.Direction));
                continue;
            }

            if (road.BackwardNodeUid is null || road.ForwardNodeUid is null)
            {
                AddDiagnostic(
                    "missing_road_endpoint",
                    $"Road 0x{road.Uid:X16} has a null endpoint reference.",
                    road.Uid);
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.MissingEndpoint, road.Direction));
                continue;
            }

            if (!double.IsFinite(road.LengthMeters) || road.LengthMeters <= 0)
            {
                AddDiagnostic(
                    "invalid_road_length",
                    $"Road 0x{road.Uid:X16} has invalid length {road.LengthMeters}.",
                    road.Uid);
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.InvalidLength, road.Direction));
                continue;
            }

            if (road.BackwardNodeUid.Value == road.ForwardNodeUid.Value)
            {
                AddDiagnostic(
                    "self_loop_road",
                    $"Road 0x{road.Uid:X16} connects a Node to itself.",
                    road.Uid);
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.SelfLoop, road.Direction));
                continue;
            }

            if (!nodes.ContainsKey(road.BackwardNodeUid.Value)
                || !nodes.ContainsKey(road.ForwardNodeUid.Value))
            {
                AddDiagnostic(
                    "unresolved_road_endpoint",
                    $"Road 0x{road.Uid:X16} references a Node absent from the graph input.",
                    road.Uid);
                roadDispositions.Add(new RoadDisposition(
                    road.Uid, RoadDispositionReason.UnresolvedEndpoint, road.Direction));
                continue;
            }

            switch (road.Direction)
            {
                case NavigationRoadDirection.ForwardOnly:
                    edges.Add(CreateEdge(road, reverse: false));
                    includedRoads++;
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.Included, road.Direction));
                    break;

                case NavigationRoadDirection.ReverseOnly:
                    edges.Add(CreateEdge(road, reverse: true));
                    includedRoads++;
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.Included, road.Direction));
                    break;

                case NavigationRoadDirection.Bidirectional:
                    edges.Add(CreateEdge(road, reverse: false));
                    edges.Add(CreateEdge(road, reverse: true));
                    includedRoads++;
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.Included, road.Direction));
                    break;

                case NavigationRoadDirection.Closed:
                    closedRoads++;
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.Closed, road.Direction));
                    break;

                case NavigationRoadDirection.Unknown:
                    excludedUnknownDirection++;
                    AddDiagnostic(
                        "unknown_road_direction",
                        $"Road 0x{road.Uid:X16} was excluded because its traffic direction could not be resolved.",
                        road.Uid);
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.ExcludedUnknownDirection, road.Direction));
                    break;

                default:
                    excludedUnknownDirection++;
                    AddDiagnostic(
                        "invalid_road_direction",
                        $"Road 0x{road.Uid:X16} has unsupported direction value {(int)road.Direction}.",
                        road.Uid);
                    roadDispositions.Add(new RoadDisposition(
                        road.Uid, RoadDispositionReason.InvalidDirection, road.Direction));
                    break;
            }
        }

        if (roadDispositions.Count != inputRoads.Length)
        {
            throw new InvalidOperationException(
                $"Road disposition accounting mismatch: {roadDispositions.Count} dispositions for {inputRoads.Length} input roads.");
        }

        var roadDispositionCounts = roadDispositions
            .GroupBy(disposition => disposition.Reason)
            .ToDictionary(group => group.Key, group => group.Count());

        var seenPrefabCurves = new HashSet<(ulong PrefabUid, int CurveIndex)>();
        int includedPrefabConnectors = 0;

        foreach (var connector in inputPrefabConnectors
            .OrderBy(item => item.PrefabUid)
            .ThenBy(item => item.CurveIndex))
        {
            if (!seenPrefabCurves.Add((connector.PrefabUid, connector.CurveIndex)))
            {
                AddDiagnostic(
                    "duplicate_prefab_curve",
                    $"Prefab 0x{connector.PrefabUid:X16} contains duplicate navigation curve {connector.CurveIndex}.");
                continue;
            }

            if (connector.CurveIndex < 0
                || !nodes.ContainsKey(connector.FromPhysicalNodeUid)
                || !nodes.ContainsKey(connector.ToPhysicalNodeUid))
            {
                AddDiagnostic(
                    "unresolved_prefab_connector",
                    $"Prefab 0x{connector.PrefabUid:X16} curve {connector.CurveIndex} references a physical node absent from the graph.");
                continue;
            }

            if (connector.FromPhysicalNodeUid == connector.ToPhysicalNodeUid)
            {
                AddDiagnostic(
                    "self_loop_prefab_curve",
                    $"Prefab 0x{connector.PrefabUid:X16} curve {connector.CurveIndex} connects a physical node to itself.");
                continue;
            }

            if (!double.IsFinite(connector.LengthMeters) || connector.LengthMeters <= 0)
            {
                AddDiagnostic(
                    "invalid_prefab_curve_length",
                    $"Prefab 0x{connector.PrefabUid:X16} curve {connector.CurveIndex} has invalid length {connector.LengthMeters}.");
                continue;
            }

            if (!double.IsFinite(connector.Start.X) || !double.IsFinite(connector.Start.Z)
                || !double.IsFinite(connector.End.X) || !double.IsFinite(connector.End.Z))
            {
                AddDiagnostic(
                    "invalid_prefab_curve_geometry",
                    $"Prefab 0x{connector.PrefabUid:X16} curve {connector.CurveIndex} has non-finite endpoint coordinates.");
                continue;
            }

            edges.Add(new NavigationEdge(
                RoadUid: 0,
                FromNodeUid: connector.FromPhysicalNodeUid,
                ToNodeUid: connector.ToPhysicalNodeUid,
                LengthMeters: connector.LengthMeters,
                RoadType: "prefab_curve",
                IsReverse: false,
                Kind: NavigationEdgeKind.PrefabCurve,
                PrefabUid: connector.PrefabUid,
                PrefabCurveIndex: connector.CurveIndex,
                FromLane: connector.FromLane,
                ToLane: connector.ToLane,
                GeometryStart: connector.Start,
                GeometryEnd: connector.End));
            includedPrefabConnectors++;
        }

        var outgoingMutable = new Dictionary<ulong, List<NavigationEdge>>();
        var destinations = new HashSet<ulong>();

        foreach (var edge in edges)
        {
            if (!outgoingMutable.TryGetValue(edge.FromNodeUid, out var list))
            {
                list = [];
                outgoingMutable.Add(edge.FromNodeUid, list);
            }

            list.Add(edge);
            destinations.Add(edge.ToNodeUid);
        }

        var outgoing = outgoingMutable.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<NavigationEdge>)pair.Value
                .OrderBy(edge => edge.Kind)
                .ThenBy(edge => edge.RoadUid)
                .ThenBy(edge => edge.PrefabUid)
                .ThenBy(edge => edge.PrefabCurveIndex)
                .ThenBy(edge => edge.IsReverse)
                .ToArray());

        var startNodes = outgoing.Keys.OrderBy(uid => uid).ToArray();
        var destinationNodes = destinations.OrderBy(uid => uid).ToArray();

        // Scale the straight-line heuristic down when a source Road length is
        // shorter than its endpoint chord. This keeps A* admissible and consistent.
        double heuristicScale = 1.0;
        foreach (var edge in edges)
        {
            var from = nodes[edge.FromNodeUid];
            var to = nodes[edge.ToNodeUid];
            var chord = Distance(from.X, from.Z, to.X, to.Z);

            if (chord > CoordinateEpsilon)
            {
                heuristicScale = Math.Min(
                    heuristicScale,
                    edge.LengthMeters / chord);
            }
        }

        if (!double.IsFinite(heuristicScale) || heuristicScale < 0)
        {
            heuristicScale = 0;
        }

        heuristicScale = Math.Min(1.0, heuristicScale);

        var graph = new NavigationGraph(
            nodes,
            outgoing,
            edges.ToArray(),
            startNodes,
            destinationNodes,
            heuristicScale);

        return new NavigationGraphBuildResult(
            graph,
            inputRoads.Length,
            includedRoads,
            excludedGpsAvoid,
            excludedUnknownDirection,
            closedRoads,
            diagnosticCount,
            diagnostics)
        {
            IncludedPrefabConnectorCount = includedPrefabConnectors,
            RoadDispositions = roadDispositions,
            RoadDispositionCounts = roadDispositionCounts
        };
    }

    private static NavigationEdge CreateEdge(NavigationRoad road, bool reverse)
    {
        ulong from = reverse ? road.ForwardNodeUid!.Value : road.BackwardNodeUid!.Value;
        ulong to = reverse ? road.BackwardNodeUid!.Value : road.ForwardNodeUid!.Value;

        return new NavigationEdge(
            road.Uid,
            from,
            to,
            road.LengthMeters,
            road.RoadType ?? string.Empty,
            reverse);
    }

    private static double Distance(double x1, double z1, double x2, double z2)
    {
        var dx = x2 - x1;
        var dz = z2 - z1;
        return Math.Sqrt(dx * dx + dz * dz);
    }
}
