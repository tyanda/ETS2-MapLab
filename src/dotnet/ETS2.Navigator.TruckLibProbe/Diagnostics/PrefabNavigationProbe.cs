using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using TruckLib;
using TruckLib.HashFs;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;
using TruckLib.Sii;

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
        var diagnostics = new List<string>();
        int loadedPrefabs = 0;
        int missingDefinitions = 0;
        int missingDescriptors = 0;
        int invalidCurveReferences = 0;
        int invalidNavNodeReferences = 0;
        int disconnectedTransitions = 0;
        int nonReciprocalTransitions = 0;

        foreach (var prefab in prefabs)
        {
            var modelName = Normalize(prefab.Model);
            if (modelName.Length == 0 || !definitions.TryGetValue(modelName, out var descriptorPath))
            {
                missingDefinitions++;
                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: no prefab_model definition for '{modelName}'.");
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

                using var source = fileSystem.Open(descriptorPath);
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                var tempPath = Path.Combine(Path.GetTempPath(), $"ets2-maplab-{Guid.NewGuid():N}.ppd");

                try
                {
                    File.WriteAllBytes(tempPath, buffer.ToArray());
                    var descriptor = PrefabDescriptor.Open(tempPath);
                    var descriptorNodes = ReadSequence(GetProperty(descriptor, "Nodes"));
                    var descriptorCurves = ReadSequence(GetProperty(descriptor, "NavCurves"));
                    var descriptorNavNodes = ReadSequence(GetProperty(descriptor, "NavNodes"));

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
                    if (originIndex < 0 || originIndex >= descriptorNodes.Count)
                    {
                        diagnostics.Add(
                            $"Prefab 0x{prefab.Uid:X16}: origin index {originIndex} is outside PPD node range 0..{descriptorNodes.Count - 1}; using descriptor node 0.");
                        originIndex = 0;
                    }

                    var localOrigin = ReadVector3(GetProperty(descriptorNodes[originIndex], "Position"));
                    var worldOriginNode = prefab.Nodes[0];
                    var worldOrigin = worldOriginNode.Position;
                    var rotation = worldOriginNode.Rotation;

                    Vector3 ToWorld(object? rawPosition)
                    {
                        var local = ReadVector3(rawPosition);
                        return Vector3.Transform(local - localOrigin, rotation) + worldOrigin;
                    }

                    var localCurves = new List<(Vector3 Start, Vector3 End, List<int> Next, List<int> Previous, int? NavNode)>();
                    for (var index = 0; index < descriptorCurves.Count; index++)
                    {
                        var curve = descriptorCurves[index];
                        var start = ToWorld(GetProperty(curve, "StartPosition"));
                        var end = ToWorld(GetProperty(curve, "EndPosition"));
                        var next = ReadIntSequence(GetProperty(curve, "NextLines") ?? GetProperty(curve, "NextCurves"));
                        var previous = ReadIntSequence(GetProperty(curve, "PreviousLines") ?? GetProperty(curve, "PrevLines") ?? GetProperty(curve, "PreviousCurves"));
                        var navNodeIndex = ReadNullableInt(GetProperty(curve, "NavNodeIndex"));

                        localCurves.Add((start, end, next, previous, navNodeIndex));
                        curves.Add(new
                        {
                            PrefabUid = prefab.Uid,
                            PrefabModel = modelName,
                            PrefabDescriptor = descriptorPath,
                            CurveIndex = index,
                            Start = Point(start),
                            End = Point(end),
                            StartRotation = GetProperty(curve, "StartRotation")?.ToString(),
                            EndRotation = GetProperty(curve, "EndRotation")?.ToString(),
                            NavNodeIndex = navNodeIndex
                        });

                        if (navNodeIndex is int navIndex && (navIndex < 0 || navIndex >= descriptorNavNodes.Count))
                        {
                            invalidNavNodeReferences++;
                            diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: curve {index} references invalid nav node index {navIndex}.");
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
                        var connections = ReadSequence(GetProperty(navNode, "Connections"));
                        foreach (var connection in connections)
                        {
                            var targetNavNode = ReadNullableInt(GetProperty(connection, "TargetNavNodeIndex"));
                            var connectionCurves = ReadIntSequence(GetProperty(connection, "CurveIndices"));
                            if (targetNavNode is int targetIndex
                                && (targetIndex < 0 || targetIndex >= descriptorNavNodes.Count))
                            {
                                invalidNavNodeReferences++;
                                diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: nav node {navIndex} references missing target nav node {targetIndex}.");
                            }

                            foreach (var curveIndex in connectionCurves)
                            {
                                if (curveIndex < 0 || curveIndex >= descriptorCurves.Count)
                                {
                                    invalidCurveReferences++;
                                    diagnostics.Add($"Prefab 0x{prefab.Uid:X16}: nav node {navIndex} references missing curve {curveIndex}.");
                                }
                            }

                            navNodes.Add(new
                            {
                                PrefabUid = prefab.Uid,
                                NavNodeIndex = navIndex,
                                Type = GetProperty(navNode, "Type")?.ToString(),
                                TargetNavNodeIndex = targetNavNode,
                                CurveIndices = connectionCurves
                            });
                        }
                    }

                    loadedPrefabs++;
                }
                finally
                {
                    try { File.Delete(tempPath); } catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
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
            LoadedPrefabCount = loadedPrefabs,
            MissingDefinitionCount = missingDefinitions,
            MissingDescriptorCount = missingDescriptors,
            CurveCount = curves.Count,
            DirectedTransitionCount = transitions.Count,
            NavNodeConnectionCount = navNodes.Count,
            InvalidCurveReferenceCount = invalidCurveReferences,
            InvalidNavNodeReferenceCount = invalidNavNodeReferences,
            TransitionEndpointGapCount = disconnectedTransitions,
            NonReciprocalTransitionCount = nonReciprocalTransitions,
            Diagnostics = diagnostics,
            Curves = curves,
            Transitions = transitions,
            NavNodeConnections = navNodes
        };

        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        return new PrefabNavigationProbeResult(
            outputPath,
            prefabs.Length,
            loadedPrefabs,
            curves.Count,
            transitions.Count,
            diagnostics.Count,
            invalidCurveReferences,
            invalidNavNodeReferences,
            disconnectedTransitions,
            nonReciprocalTransitions);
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

    private static object? GetProperty(object? instance, string name)
    {
        if (instance is null) return null;
        return instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(instance);
    }

    private static List<object> ReadSequence(object? value)
    {
        if (value is not IEnumerable sequence || value is string) return [];
        return sequence.Cast<object?>().Where(item => item is not null).Cast<object>().ToList();
    }

    private static List<int> ReadIntSequence(object? value)
    {
        return ReadSequence(value)
            .Select(item => ReadNullableInt(item))
            .Where(item => item.HasValue)
            .Select(item => item!.Value)
            .ToList();
    }

    private static int? ReadNullableInt(object? value)
    {
        if (value is null) return null;
        try { return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture); }
        catch (FormatException) { return null; }
        catch (InvalidCastException) { return null; }
        catch (OverflowException) { return null; }
    }

    private static Vector3 ReadVector3(object? value)
    {
        if (value is Vector3 vector) return vector;
        if (value is null) throw new InvalidDataException("PPD vector is null.");

        var x = Convert.ToSingle(GetProperty(value, "X"), System.Globalization.CultureInfo.InvariantCulture);
        var y = Convert.ToSingle(GetProperty(value, "Y"), System.Globalization.CultureInfo.InvariantCulture);
        var z = Convert.ToSingle(GetProperty(value, "Z"), System.Globalization.CultureInfo.InvariantCulture);
        var result = new Vector3(x, y, z);
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z))
            throw new InvalidDataException("PPD vector contains non-finite coordinates.");
        return result;
    }

    private static string Normalize(object? value)
    {
        return value?.ToString()?.Trim().Trim('"') ?? string.Empty;
    }
}

internal sealed record PrefabNavigationProbeResult(
    string OutputPath,
    int PrefabCount,
    int LoadedPrefabCount,
    int CurveCount,
    int TransitionCount,
    int DiagnosticCount,
    int InvalidCurveReferenceCount,
    int InvalidNavNodeReferenceCount,
    int TransitionEndpointGapCount,
    int NonReciprocalTransitionCount);
