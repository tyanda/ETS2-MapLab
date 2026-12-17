using System.Text.Json.Serialization;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

public record MapDiagnosticReport(
    [property: JsonPropertyName("execution_status")] string ExecutionStatus,
    [property: JsonPropertyName("integrity_status")] string IntegrityStatus,
    [property: JsonPropertyName("fatal_error")] string? FatalError,
    [property: JsonPropertyName("map_format_version")] uint MapFormatVersion,
    [property: JsonPropertyName("requested_sectors")] int RequestedSectors,
    [property: JsonPropertyName("loaded_sectors")] int LoadedSectors,
    [property: JsonPropertyName("node_count")] int NodeCount,
    [property: JsonPropertyName("road_count")] int RoadCount,
    [property: JsonPropertyName("prefab_count")] int PrefabCount,
    [property: JsonPropertyName("unresolved_references")] List<UnresolvedRef> UnresolvedReferences,
    [property: JsonPropertyName("discovery_warnings")] List<string> DiscoveryWarnings,
    [property: JsonPropertyName("sample_roads")] List<RoadDiagnostic> SampleRoads,
    [property: JsonPropertyName("summary")] UnresolvedSummary Summary
);

public record UnresolvedRef(
    [property: JsonPropertyName("owner_uid")] string OwnerUid,
    [property: JsonPropertyName("owner_type")] string OwnerType,
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("missing_uid")] string? MissingUid,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("classification")] string Classification
);

public record RoadDiagnostic(
    [property: JsonPropertyName("uid")] string Uid,
    [property: JsonPropertyName("backward_node")] string? BackwardNode,
    [property: JsonPropertyName("forward_node")] string? ForwardNode,
    [property: JsonPropertyName("length")] float Length,
    [property: JsonPropertyName("road_type")] string RoadType
);

public record UnresolvedSummary(
    [property: JsonPropertyName("null_required_reference")] int NullRequiredReference,
    [property: JsonPropertyName("not_resolved_in_loaded_cluster")] int NotResolvedInLoadedCluster,
    [property: JsonPropertyName("unresolved_reference_instance_mismatch")] int UnresolvedReferenceInstanceMismatch,
    [property: JsonPropertyName("inconsistent_link")] int InconsistentLink,
    [property: JsonPropertyName("total")] int Total
);
