using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TruckLib;
using TruckLib.ScsMap;
using TruckLib.Sii;
using ETS2.Navigator.Routing;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

/// <summary>
/// Resolves travel direction from the road-look lane configuration.
/// Road item red/green endpoints describe geometry orientation, not access direction.
/// </summary>
internal sealed class RoadDirectionCatalog
{
    private readonly Dictionary<string, Unit> roadLooks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool?> truckLaneAccess = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> warnings = [];

    public IReadOnlyList<string> Warnings => warnings;

    public static RoadDirectionCatalog Load(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        var catalog = new RoadDirectionCatalog();

        catalog.LoadUnits(
            fileSystem,
            ["/def/world/road_look.template.sii", "/def/world/road_look.sii"],
            "road_look",
            catalog.roadLooks);

        var trafficLanes = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        catalog.LoadUnits(
            fileSystem,
            ["/def/world/traffic_lane.sii", "/def/world/traffic_lane.template.sii"],
            "traffic_lane_data",
            trafficLanes);

        foreach (var lane in trafficLanes.Values)
        {
            var rules = ReadArray(lane, "traffic_rules[]");
            if (rules.Count == 0)
            {
                catalog.truckLaneAccess[lane.Name] = false;
                continue;
            }

            bool truckAllowed = false;
            bool truckDenied = false;
            bool unknownRule = false;

            foreach (var rule in rules)
            {
                // Spawn density rules do not grant or deny player access.
                if (rule.StartsWith("traffic_rule.s_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var classification = ClassifyTrafficRule(rule);
                if (classification == false)
                {
                    truckDenied = true;
                }
                else if (classification == true)
                {
                    truckAllowed = true;
                }
                else
                {
                    unknownRule = true;
                }
            }

            // A restriction wins over a general road-access rule. Spawn-only
            // rules (s_*) do not grant lane access to trucks.
            catalog.truckLaneAccess[lane.Name] = truckDenied
                ? false
                : truckAllowed ? true : unknownRule ? null : false;
        }

        if (catalog.roadLooks.Count == 0)
        {
            catalog.warnings.Add(
                "No road_look definitions were loaded; road travel directions will remain unknown.");
        }

        if (trafficLanes.Count == 0)
        {
            catalog.warnings.Add(
                "No traffic_lane definitions were loaded; truck access cannot be resolved.");
        }

        return catalog;
    }

    public NavigationRoadDirection Resolve(Road road)
    {
        ArgumentNullException.ThrowIfNull(road);

        // ShowInUiMap is a rendering flag, not a traffic-access restriction.
        // Hidden road geometry can still be part of a valid driving route.
        if (HasConfiguredOverride(road.Left?.Variant)
            || HasConfiguredOverride(road.Right?.Variant)
            || HasConfiguredOverride(road.Left?.TrafficRule)
            || HasConfiguredOverride(road.Right?.TrafficRule))
        {
            return NavigationRoadDirection.Unknown;
        }

        var roadLookName = road.RoadType.ToString();
        if (string.IsNullOrWhiteSpace(roadLookName)
            || !roadLooks.TryGetValue(roadLookName, out var roadLook))
        {
            return NavigationRoadDirection.Unknown;
        }

        var left = ResolveSide(roadLook, "lanes_left[]");
        var right = ResolveSide(roadLook, "lanes_right[]");

        if (left is null || right is null)
        {
            return NavigationRoadDirection.Unknown;
        }

        // In right-hand traffic the right lane group follows the road item's
        // backward -> forward axis. Left-hand traffic reverses that AI pathing.
        bool forward = road.LeftHandTraffic ? left.Value : right.Value;
        bool reverse = road.LeftHandTraffic ? right.Value : left.Value;

        if (forward && reverse)
        {
            return NavigationRoadDirection.Bidirectional;
        }

        if (forward)
        {
            return NavigationRoadDirection.ForwardOnly;
        }

        if (reverse)
        {
            return NavigationRoadDirection.ReverseOnly;
        }

        return NavigationRoadDirection.Closed;
    }

    private bool? ResolveSide(Unit roadLook, string attributeName)
    {
        var laneNames = ReadArray(roadLook, attributeName);
        if (laneNames.Count == 0)
        {
            return false;
        }

        bool hasTruckLane = false;
        bool hasUnknownLane = false;

        foreach (var laneName in laneNames)
        {
            if (!truckLaneAccess.TryGetValue(laneName, out var allowsTruck))
            {
                hasUnknownLane = true;
                continue;
            }

            if (allowsTruck == true)
            {
                hasTruckLane = true;
                break;
            }

            if (allowsTruck is null)
            {
                hasUnknownLane = true;
            }
        }

        return hasTruckLane ? true : hasUnknownLane ? null : false;
    }

    private void LoadUnits(
        IFileSystem fileSystem,
        IEnumerable<string> paths,
        string expectedClass,
        Dictionary<string, Unit> destination)
    {
        bool loadedAny = false;

        foreach (var path in paths)
        {
            if (!fileSystem.FileExists(path))
            {
                continue;
            }

            try
            {
                var sii = SiiFile.Open(path, fileSystem, ignoreMissingIncludes: true);
                foreach (var unit in sii.Units.Where(unit =>
                    string.Equals(unit.Class, expectedClass, StringComparison.OrdinalIgnoreCase)))
                {
                    destination[unit.Name] = unit;
                }

                loadedAny = true;
            }
            catch (Exception ex)
            {
                warnings.Add(
                    $"Could not parse {path}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (!loadedAny)
        {
            warnings.Add($"Definition file not found or unreadable for {expectedClass}.");
        }
    }

    private static bool? ClassifyTrafficRule(string ruleName)
    {
        var rule = ruleName.Trim().ToLowerInvariant();

        // Explicit truck restrictions take precedence over traffic_rule.road.
        if (rule is "traffic_rule.no_trucks"
            or "traffic_rule.trucks_forbidden"
            or "traffic_rule.cars_only"
            or "traffic_rule.car_only"
            or "traffic_rule.bus_only"
            or "traffic_rule.pedestrians_only")
        {
            return false;
        }

        // These rules explicitly allow trucks. Do not treat arbitrary names
        // containing "truck" as access rules: s_truck_* rules control spawning.
        if (rule is "traffic_rule.road"
            or "traffic_rule.trucks_only")
        {
            return true;
        }

        // Overtaking, speed, and other lane behavior rules do not establish
        // vehicle access by themselves.
        return null;
    }

    private static bool HasConfiguredOverride(object? value)
    {
        var text = Normalize(value);
        return text.Length > 0
            && !string.Equals(text, "null", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(text, "0", StringComparison.Ordinal);
    }

    private static List<string> ReadArray(Unit unit, string attributeName)
    {
        if (!unit.Attributes.TryGetValue(attributeName, out var rawValue))
        {
            return [];
        }

        object? value = rawValue;
        if (value is null)
        {
            return [];
        }

        if (value is string)
        {
            var single = Normalize(value);
            return single.Length == 0 ? [] : [single];
        }

        if (value is IEnumerable sequence)
        {
            return sequence
                .Cast<object?>()
                .Select(Normalize)
                .Where(item => item.Length > 0)
                .ToList();
        }

        var scalar = Normalize(value);
        return scalar.Length == 0 ? [] : [scalar];
    }

    private static string Normalize(object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        return value.ToString()?.Trim().Trim('"') ?? string.Empty;
    }
}
