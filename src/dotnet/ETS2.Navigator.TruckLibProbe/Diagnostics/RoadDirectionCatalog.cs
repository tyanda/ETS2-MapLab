using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TruckLib;
using TruckLib.ScsMap;
using TruckLib.Sii;
using ETS2.Navigator.Routing;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

internal sealed record RoadDirectionResolution(
    NavigationRoadDirection Direction,
    IReadOnlyList<string> Reasons,
    string LeftLookName,
    string RightLookName,
    string? LeftResolvedDefinitionKey,
    string? RightResolvedDefinitionKey);

/// <summary>
/// Resolves travel direction from the road-look lane configuration.
/// Road item red/green endpoints describe geometry orientation, not access direction.
/// </summary>
internal sealed class RoadDirectionCatalog
{
    private readonly Dictionary<string, Unit> roadLooks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Unit> roadTemplateVariants = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool?> truckLaneAccess = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> warnings = [];

    public IReadOnlyList<string> Warnings => warnings;

    public static RoadDirectionCatalog Load(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        var catalog = new RoadDirectionCatalog();

        string[] roadDefinitionFiles =
        [
            "/def/world/road_look.template.sii",
            "/def/world/road_look.sii"
        ];

        catalog.LoadUnits(
            fileSystem,
            roadDefinitionFiles,
            "road_look",
            catalog.roadLooks);

        // A RoadSide.Variant stores the selected short variant name (for example
        // "truck_lane"), while road_look.template_variants_left/right[] point to
        // road_template_variant units that declare variant_names[] and lane overrides.
        catalog.LoadUnits(
            fileSystem,
            roadDefinitionFiles,
            "road_template_variant",
            catalog.roadTemplateVariants,
            warnIfEmpty: false);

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

    public NavigationRoadDirection Resolve(Road road) =>
        ResolveDetailed(road).Direction;

    public RoadDirectionResolution ResolveDetailed(Road road)
    {
        ArgumentNullException.ThrowIfNull(road);

        var reasons = new List<string>();

        // ShowInUiMap is a rendering flag, not a traffic-access restriction.
        // Hidden road geometry can still be part of a valid driving route.
        // TrafficRule is a separate rule-variant reference and is intentionally
        // unresolved until its semantics are parsed rather than guessed.
        if (HasConfiguredOverride(road.Left?.TrafficRule))
        {
            reasons.Add("traffic_rule_left");
        }

        if (HasConfiguredOverride(road.Right?.TrafficRule))
        {
            reasons.Add("traffic_rule_right");
        }

        var leftLookName = ResolveLookName(road.Left?.Look, road.RoadType);
        var rightLookName = ResolveLookName(road.Right?.Look, road.RoadType);

        if (reasons.Count > 0)
        {
            return new RoadDirectionResolution(
                NavigationRoadDirection.Unknown,
                reasons,
                leftLookName,
                rightLookName,
                null,
                null);
        }

        bool leftLookResolved = DefinitionKeyLookup.TryGet(
            roadLooks, leftLookName, "road.", out var leftRoadLook, out var leftResolvedKey);
        bool rightLookResolved = DefinitionKeyLookup.TryGet(
            roadLooks, rightLookName, "road.", out var rightRoadLook, out var rightResolvedKey);

        if (!leftLookResolved)
        {
            reasons.Add("road_look_left_missing");
        }

        if (!rightLookResolved)
        {
            reasons.Add("road_look_right_missing");
        }

        if (reasons.Count > 0)
        {
            return new RoadDirectionResolution(
                NavigationRoadDirection.Unknown,
                reasons,
                leftLookName,
                rightLookName,
                leftLookResolved ? leftResolvedKey : null,
                rightLookResolved ? rightResolvedKey : null);
        }

        var left = ResolveSide(
            leftRoadLook,
            "lanes_left[]",
            "template_variants_left[]",
            road.Left?.Variant,
            "left",
            out var leftReason);

        var right = ResolveSide(
            rightRoadLook,
            "lanes_right[]",
            "template_variants_right[]",
            road.Right?.Variant,
            "right",
            out var rightReason);

        if (left is null && leftReason is not null)
        {
            reasons.Add(leftReason);
        }

        if (right is null && rightReason is not null)
        {
            reasons.Add(rightReason);
        }

        if (left is null || right is null)
        {
            if (reasons.Count == 0)
            {
                reasons.Add("road_direction_unresolved");
            }

            return new RoadDirectionResolution(
                NavigationRoadDirection.Unknown,
                reasons,
                leftLookName,
                rightLookName,
                leftResolvedKey,
                rightResolvedKey);
        }

        // In right-hand traffic the right lane group follows the road item's
        // backward -> forward axis. Left-hand traffic reverses that AI pathing.
        bool forward = road.LeftHandTraffic ? left.Value : right.Value;
        bool reverse = road.LeftHandTraffic ? right.Value : left.Value;

        var direction = forward && reverse
            ? NavigationRoadDirection.Bidirectional
            : forward
                ? NavigationRoadDirection.ForwardOnly
                : reverse
                    ? NavigationRoadDirection.ReverseOnly
                    : NavigationRoadDirection.Closed;

        return new RoadDirectionResolution(
            direction,
            Array.Empty<string>(),
            leftLookName,
            rightLookName,
            leftResolvedKey,
            rightResolvedKey);
    }

    private string ResolveLookName(object? sideLook, object? roadType)
    {
        var sideLookName = Normalize(sideLook);
        return sideLookName.Length > 0 ? sideLookName : Normalize(roadType);
    }

    private bool? ResolveSide(
        Unit roadLook,
        string lanesAttribute,
        string variantsAttribute,
        object? selectedVariant,
        string sideName,
        out string? unknownReason)
    {
        unknownReason = null;
        var laneNames = ReadArray(roadLook, lanesAttribute);
        var variantName = Normalize(selectedVariant);

        if (variantName.Length > 0)
        {
            var matchingVariants = new List<Unit>();
            foreach (var variantReference in ReadArray(roadLook, variantsAttribute))
            {
                if (DefinitionKeyLookup.TryGet(
                        roadTemplateVariants,
                        variantReference,
                        "road_template_variant.",
                        out var variant,
                        out _)
                    && ReadArray(variant, "variant_names[]")
                        .Contains(variantName, StringComparer.OrdinalIgnoreCase))
                {
                    matchingVariants.Add(variant);
                }
            }

            // Never silently fall back to the base lane layout when a selected
            // variant cannot be resolved or more than one definition matches it.
            if (matchingVariants.Count != 1)
            {
                unknownReason = $"road_template_variant_{sideName}_unresolved";
                return null;
            }

            // A variant may override only one side. If the requested side is not
            // present in that variant, retain the base lanes from the road look.
            if (TryReadArray(matchingVariants[0], lanesAttribute, out var overriddenLanes))
            {
                laneNames = overriddenLanes;
            }
        }

        if (laneNames.Count == 0)
        {
            return false;
        }

        bool hasTruckLane = false;
        bool hasUnknownLane = false;

        foreach (var laneName in laneNames)
        {
            if (!DefinitionKeyLookup.TryGet(
                    truckLaneAccess,
                    laneName,
                    "traffic_lane_data.",
                    out var allowsTruck,
                    out _))
            {
                hasUnknownLane = true;
                unknownReason ??= $"traffic_lane_data_{sideName}_missing";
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
                unknownReason ??= $"traffic_lane_access_{sideName}_unknown";
            }
        }

        return hasTruckLane ? true : hasUnknownLane ? null : false;
    }

    private void LoadUnits(
        IFileSystem fileSystem,
        IEnumerable<string> paths,
        string expectedClass,
        Dictionary<string, Unit> destination,
        bool warnIfEmpty = true)
    {
        int loadedUnits = 0;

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
                    loadedUnits++;
                }
            }
            catch (Exception ex)
            {
                warnings.Add(
                    $"Could not parse {path}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (loadedUnits == 0 && warnIfEmpty)
        {
            warnings.Add($"No {expectedClass} definitions were loaded.");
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
        return TryReadArray(unit, attributeName, out var values) ? values : [];
    }

    private static bool TryReadArray(
        Unit unit,
        string attributeName,
        out List<string> values)
    {
        if (!unit.Attributes.TryGetValue(attributeName, out var rawValue))
        {
            values = [];
            return false;
        }

        if (rawValue is null)
        {
            values = [];
            return true;
        }

        if (rawValue is string)
        {
            var single = Normalize(rawValue);
            values = single.Length == 0 ? [] : [single];
            return true;
        }

        if (rawValue is IEnumerable sequence)
        {
            values = sequence
                .Cast<object?>()
                .Select(Normalize)
                .Where(item => item.Length > 0)
                .ToList();
            return true;
        }

        var scalar = Normalize(rawValue);
        values = scalar.Length == 0 ? [] : [scalar];
        return true;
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
