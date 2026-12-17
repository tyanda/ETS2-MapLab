using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using TruckLib;
using TruckLib.HashFs;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;
using TruckLib.Sii;
using ETS2.Navigator.Routing;
using NavigationMapPoint = ETS2.Navigator.Routing.MapPoint;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

/// <summary>
/// Extracts prefab AI navigation curves from PPD descriptors.
/// This is deliberately exported as a separate graph: physical prefab nodes
/// are not connected to road edges until their mapping has been validated.
/// </summary>
internal static class PrefabNavigationProbe
{
    private const float ConnectionToleranceMeters = 2.0f;

    public static PrefabNavigationProbeResult Run(
        IFileSystem fileSystem,
        IEnumerable<Prefab> sourcePrefabs,
        string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(sourcePrefabs);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        var prefabs = sourcePrefabs.OrderBy(prefab => prefab.Uid).ToArray();
        var definitions = LoadPrefabDefinitions(fileSystem);
        var curves = new List<object>();
        var transitions = new List<object>();
        var navNodes = new List<object>();
        var prefabConnectors = new List<NavigationPrefabConnector>();
        var diagnostics = new List<string>();
        int loadedPrefabs = 0;
        int missingDefinitions = 0;
        int missingDescriptors = 0;
        int invalidCurveReferences = 0;
        int invalidNavNodeReferences = 0;
        int disconnectedTransitions = 0;
        int nonReciprocalTransitions = 0;
        int navNodeConnectionCount = 0;

        foreach (var prefab in prefabs)
        {
            var modelName = Normalize(prefab.Model);
            if (modelName.Length == 0
                || !DefinitionKeyLookup.TryGet(
                    definitions,
                    modelName,
                    "prefab_model.",
                    out var descriptorPath,
                    out var resolvedDefinitionKey))
            {
                missingDefinitions++;
                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: no exact or namespace-qualified prefab_model definition for '{modelName}'.");
                continue;
            }

            try
            {
                if (!fileSystem.FileExists(descriptorPath))
                {
                    missingDescriptors++;
                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: PPD not found: {descriptorPath}.");
                    continue;
                }

                // TruckLib can read the descriptor directly from the mounted archive.
                // Avoid copying proprietary game assets to a temporary file.
                var descriptor = PrefabDescriptor.Open(descriptorPath, fileSystem);
                var descriptorNodes = descriptor.Nodes;
                var descriptorCurves = descriptor.NavCurves;
                var descriptorNavNodes = descriptor.NavNodes;

                if (descriptorNodes.Count == 0)
                {
                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: PPD contains no control nodes ({descriptorPath}).");
                    continue;
                }

                if (descriptorCurves.Count == 0)
                {
                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: PPD contains no AI navigation curves ({descriptorPath}).");
                    loadedPrefabs++;
                    continue;
                }

                if (prefab.Nodes is null || prefab.Nodes.Count == 0)
                {
                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: map prefab has no resolved physical nodes.");
                    continue;
                }

                var originIndex = (int)prefab.Origin;
                if (originIndex >= descriptorNodes.Count)
                {
                    diagnostics.Add(
                        $"Prefab 0x{prefab.Uid:X16}: origin index {originIndex} is outside PPD node range 0..{descriptorNodes.Count - 1}.");
                    continue;
                }

                if (prefab.Nodes.Count != descriptorNodes.Count)
                {
                    diagnostics.Add(
                        $"Prefab 0x{prefab.Uid:X16}: physical node count {prefab.Nodes.Count} differs from PPD control node count {descriptorNodes.Count}; world transform and connector mapping are withheld.");
                    continue;
                }

                // TruckLib rotates Prefab.Nodes when the PPD origin changes.
                // Convert a PPD node index to the current map-node list index.
                int ToMapNodeIndex(int ppdNodeIndex) =>
                    ((ppdNodeIndex - originIndex) % prefab.Nodes.Count + prefab.Nodes.Count) % prefab.Nodes.Count;

                ulong? PhysicalNodeUid(int ppdNodeIndex)
                {
                    if (ppdNodeIndex < 0 || ppdNodeIndex >= descriptorNodes.Count
                        || prefab.Nodes.Count != descriptorNodes.Count)
                        return null;

                    return prefab.Nodes[ToMapNodeIndex(ppdNodeIndex)].Uid;
                }

                // TruckLib's PrefabCreator places PPD node 0 at the prefab's
                // map-space origin and subtracts the rotated local offset.
                // Use the physical node corresponding to PPD node 0, not Nodes[0]
                // blindly: the latter is the currently selected prefab origin.
                var localNodeZero = descriptorNodes[0].Position;
                var worldNodeZero = prefab.Nodes[ToMapNodeIndex(0)];
                var worldOrigin = worldNodeZero.Position;
                var prefabRotation = worldNodeZero.Rotation;

                Vector3 ToWorld(Vector3 localPosition)
                {
                    return worldOrigin - Vector3.Transform(localPosition - localNodeZero, prefabRotation);
                }

                    var localCurves = new List<(Vector3 Start, Vector3 End, List<int> Next, List<int> Previous, int NavNode)>();
                    for (var index = 0; index < descriptorCurves.Count; index++)
                    {
                        var curve = descriptorCurves[index];
                        var start = ToWorld(curve.StartPosition);
                        var end = ToWorld(curve.EndPosition);
                        var next = curve.NextLines.Select(value => (int)value).ToList();
                        var previous = curve.PreviousLines.Select(value => (int)value).ToList();
                        var navNodeIndex = curve.NavNodeIndex <= int.MaxValue
                            ? (int)curve.NavNodeIndex
                            : -1;

                        localCurves.Add((start, end, next, previous, navNodeIndex));
                        var startPpdNode = (int)curve.LeadsToNodes.StartNode;
                        var endPpdNode = (int)curve.LeadsToNodes.EndNode;
                        var startPhysicalNodeUid = PhysicalNodeUid(startPpdNode);
                        var endPhysicalNodeUid = PhysicalNodeUid(endPpdNode);

                        if (startPhysicalNodeUid is null || endPhysicalNodeUid is null)
                        {
                            diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} control-node mapping is unavailable (start={startPpdNode}, end={endPpdNode}).");
                        }
                        else
                        {
                            prefabConnectors.Add(new NavigationPrefabConnector(
                                PrefabUid: prefab.Uid,
                                CurveIndex: index,
                                FromPhysicalNodeUid: startPhysicalNodeUid.Value,
                                ToPhysicalNodeUid: endPhysicalNodeUid.Value,
                                FromPpdNodeIndex: startPpdNode,
                                ToPpdNodeIndex: endPpdNode,
                                FromLane: curve.LeadsToNodes.StartLane,
                                ToLane: curve.LeadsToNodes.EndLane,
                                LengthMeters: curve.Length,
                                Start: new NavigationMapPoint(start.X, start.Z),
                                End: new NavigationMapPoint(end.X, end.Z)));
                        }

                        curves.Add(new
                        {
                            PrefabUid = prefab.Uid,
                            PrefabModel = modelName,
                            PrefabModelDefinition = resolvedDefinitionKey,
                            PrefabDescriptor = descriptorPath,
                            CurveIndex = index,
                            Start = Point(start),
                            End = Point(end),
                            StartRotation = QuaternionValue(curve.StartRotation),
                            EndRotation = QuaternionValue(curve.EndRotation),
                            NavNodeIndex = navNodeIndex,
                            LeadsToNodes = new
                            {
                                EndNode = curve.LeadsToNodes.EndNode,
                                EndLane = curve.LeadsToNodes.EndLane,
                                StartNode = curve.LeadsToNodes.StartNode,
                                StartLane = curve.LeadsToNodes.StartLane
                            },
                            StartPhysicalNodeUid = startPhysicalNodeUid,
                            EndPhysicalNodeUid = endPhysicalNodeUid
                        });

                        if (navNodeIndex < 0 || navNodeIndex >= descriptorNavNodes.Count)
                        {
                            invalidNavNodeReferences++;
                            diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} references invalid nav node index {navNodeIndex}.");
                        }
                    }

                    for (var index = 0; index < localCurves.Count; index++)
                    {
                        foreach (var nextIndex in localCurves[index].Next)
                        {
                            if (nextIndex < 0 || nextIndex >= localCurves.Count)
                            {
                                invalidCurveReferences++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} references missing next curve {nextIndex}.");
                                continue;
                            }

                            var gap = Vector3.Distance(localCurves[index].End, localCurves[nextIndex].Start);
                            if (gap > ConnectionToleranceMeters)
                            {
                                disconnectedTransitions++;
                            }

                            bool reciprocal = localCurves[nextIndex].Previous.Contains(index);
                            if (!reciprocal)
                            {
                                nonReciprocalTransitions++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} lists next curve {nextIndex}, but the target does not list it as previous.");
                            }

                            transitions.Add(new
                            {
                                PrefabUid = prefab.Uid,
                                FromCurve = index,
                                ToCurve = nextIndex,
                                EndpointGapMeters = gap,
                                WithinTolerance = gap <= ConnectionToleranceMeters,
                                ReciprocalPreviousReference = reciprocal
                            });
                        }

                        foreach (var previousIndex in localCurves[index].Previous)
                        {
                            if (previousIndex < 0 || previousIndex >= localCurves.Count)
                            {
                                invalidCurveReferences++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} references missing previous curve {previousIndex}.");
                                continue;
                            }

                            if (!localCurves[previousIndex].Next.Contains(index))
                            {
                                nonReciprocalTransitions++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} lists previous curve {previousIndex}, but the source does not list it as next.");
                            }
                        }
                    }

                    for (var navIndex = 0; navIndex < descriptorNavNodes.Count; navIndex++)
                    {
                        var navNode = descriptorNavNodes[navIndex];
                        var connections = navNode.Connections.Select(connection => new
                        {
                            TargetNodeIndex = (int)connection.TargetNodeIndex,
                            connection.Length,
                            CurveIndices = connection.CurveIndices.Select(value => (int)value).ToArray()
                        }).ToArray();

                        navNodeConnectionCount += connections.Length;
                        foreach (var connection in connections)
                        {
                            if (!descriptorNavNodes.Any(node => node.Index == connection.TargetNodeIndex))
                            {
                                invalidNavNodeReferences++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: nav node {navIndex} references missing target nav node {connection.TargetNodeIndex}.");
                            }

                            foreach (var curveIndex in connection.CurveIndices)
                            {
                                if (curveIndex < 0 || curveIndex >= descriptorCurves.Count)
                                {
                                    invalidCurveReferences++;
                                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: nav node {navIndex} references missing curve {curveIndex}.");
                                }
                            }
                        }

                        navNodes.Add(new
                        {
                            PrefabUid = prefab.Uid,
                            NavNodeIndex = navNode.Index,
                            Type = navNode.Type.ToString(),
                            Connections = connections
                        });
                    }

                loadedPrefabs++;
            }
            catch (Exception ex)
            {
                diagnostics.Add(
                    $"Prefab 0x{prefab.Uid:X16} ({descriptorPath}): {ex.GetType().Name}: {ex.Message}");
            }
        }

        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(outputDirectory, "prefab_navigation_graph.json");
        var report = new
        {
            CreatedUtc = DateTimeOffset.UtcNow,
            CoordinateSpace = "ETS2 world coordinates (X/Y/Z)",
            ConnectionToleranceMeters = ConnectionToleranceMeters,
            PrefabCount = prefabs.Length,
            DefinitionKeyCount = definitions.Count,
            MatchedModelKeyCount = prefabs.Length - missingDefinitions,
            LoadedPrefabCount = loadedPrefabs,
            MissingDefinitionCount = missingDefinitions,
            MissingDescriptorCount = missingDescriptors,
            CurveCount = curves.Count,
            DirectedTransitionCount = transitions.Count,
            NavNodeCount = navNodes.Count,
            NavNodeConnectionCount = navNodeConnectionCount,
            PrefabConnectorCount = prefabConnectors.Count,
            InvalidCurveReferenceCount = invalidCurveReferences,
            InvalidNavNodeReferenceCount = invalidNavNodeReferences,
            TransitionEndpointGapCount = disconnectedTransitions,
            NonReciprocalTransitionCount = nonReciprocalTransitions,
            Diagnostics = diagnostics,
            Curves = curves,
            Transitions = transitions,
            NavNodeConnections = navNodes,
            PrefabConnectors = prefabConnectors
        };

        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        return new PrefabNavigationProbeResult(
            outputPath,
            prefabs.Length,
            loadedPrefabs,
            definitions.Count,
            missingDefinitions,
            missingDescriptors,
            curves.Count,
            transitions.Count,
            navNodeConnectionCount,
            prefabConnectors.Count,
            diagnostics.Count,
            invalidCurveReferences,
            invalidNavNodeReferences,
            disconnectedTransitions,
            nonReciprocalTransitions,
            prefabConnectors.ToArray());
    }

    private static Dictionary<string, string> LoadPrefabDefinitions(IFileSystem fileSystem)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var definitionFiles = fileSystem.GetFiles("/def/world")
            .Select(NormalizeDefinitionPath)
            .Where(path => path.EndsWith(".sii", StringComparison.OrdinalIgnoreCase)
                && (Path.GetFileName(path) ?? path).Contains("prefab", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var path in definitionFiles)
        {
            try
            {
                var sii = SiiFile.Open(path, fileSystem, ignoreMissingIncludes: true);
                foreach (var unit in sii.Units.Where(unit =>
                    string.Equals(unit.Class, "prefab_model", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!unit.Attributes.TryGetValue("model_desc", out var rawModelPath)
                        || rawModelPath is null)
                    {
                        continue;
                    }

                    var modelPath = Normalize(rawModelPath);
                    if (modelPath.Length == 0)
                    {
                        continue;
                    }

                    var changedModelPath = Path.ChangeExtension(modelPath, ".ppd") ?? modelPath;
                    var ppdPath = changedModelPath.Replace('\\', '/');
                    if (!ppdPath.StartsWith('/'))
                    {
                        ppdPath = "/" + ppdPath;
                    }

                    result[unit.Name] = ppdPath;
                }
            }
            catch (Exception)
            {
                // A broken optional definition file must not prevent probing other DLC archives.
            }
        }

        return result;
    }

    private static string NormalizeDefinitionPath(string path)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        return normalized.StartsWith("def/world/", StringComparison.OrdinalIgnoreCase)
            ? "/" + normalized
            : "/def/world/" + normalized;
    }

    private static object Point(Vector3 point) => new { X = point.X, Y = point.Y, Z = point.Z };

    private static object QuaternionValue(Quaternion value) => new
    {
        X = value.X,
        Y = value.Y,
        Z = value.Z,
        W = value.W
    };

    private static string Normalize(object? value)
    {
        return value?.ToString()?.Trim().Trim('"') ?? string.Empty;
    }
}

internal sealed record PrefabNavigationProbeResult(
    string OutputPath,
    int PrefabCount,
    int LoadedPrefabCount,
    int DefinitionKeyCount,
    int MissingDefinitionCount,
    int MissingDescriptorCount,
    int CurveCount,
    int TransitionCount,
    int NavNodeConnectionCount,
    int PrefabConnectorCount,
    int DiagnosticCount,
    int InvalidCurveReferenceCount,
    int InvalidNavNodeReferenceCount,
    int TransitionEndpointGapCount,
    int NonReciprocalTransitionCount,
    IReadOnlyList<NavigationPrefabConnector> Connectors);
