# Road Graph Recovery Plan — Zero Edges

**Status:** In progress; forensic audit and initial resolver/diagnostic implementation are in PR #5; local sector-cluster validation is pending  
**Date:** 2026-12-17  
**Repository:** [tyanda/ETS2-MapLab](https://github.com/tyanda/ETS2-MapLab)  
**Related architecture:** [ETS2 Navigator — Architecture & Delivery Plan](NAVIGATOR_ARCHITECTURE_PLAN.md)

---

## Current execution status

- Phase 0 repository/branch separation and Phase 1 source-path accounting: documented in [ROAD_GRAPH_FORENSIC_FINDINGS.md](ROAD_GRAPH_FORENSIC_FINDINGS.md).
- Confirmed Road disposition accounting: 146,391 = 362 GPS-avoid + 146,029 unknown direction in the supplied baseline.
- Added exact-first, namespace-qualified definition lookup for RoadLook and prefab model keys; variant and traffic-lane references remain exact unit-name lookups.
- Removed the incorrect assumption that a non-empty RoadSide.TrafficRule alone makes a road direction unknown.
- Added one terminal disposition per input Road and a hard accounting invariant.
- Added Python parser and .NET regression checks to GitHub Actions. Latest CI build and test steps pass.
- Not yet validated against the installed ETS2 archives after these changes. The focused local sector-cluster run remains the next acceptance gate; the full 603-sector scan remains deferred.

## 1. Objective

Establish, with reproducible evidence, why the supplied full-archive probe reports **146,391 Road items but 0 included roads and 0 directed edges**. Then repair the data pipeline in small, independently testable steps without weakening binary parsing or inventing road connectivity.

The first success criterion is not a complete Europe-wide router. It is **one correctly decoded real Road producing a valid graph edge with verified endpoints and movement semantics**, followed by a validated cluster of adjacent sectors.

This plan complements the Navigator architecture plan. It addresses the current zero-edge investigation and defines the evidence gates that must be passed before broader routing, telemetry or UI work.

## 2. Scope boundaries

The repository contains two related but distinct tracks:

1. **Python MapLab research tools** (src/ets2_maplab): byte-level format inspection, .base parsing, fixtures and independent diagnostics.
2. **.NET ETS2 Navigator** (src/dotnet): TruckLib-based map loading, project-owned DTOs, graph compilation, routing, telemetry and WPF application.

Do not assume that a finding in the Python parser automatically explains a result produced by the .NET archive probe, or vice versa. Every investigation result must identify the exact repository, branch, commit, project, executable and input manifest.

The public default-branch README describes the Python parser and the planned .NET architecture. Local development branches and local-only projects may contain code not represented on the default branch. Record this distinction before attributing a defect to a file or method.

## 3. Baseline evidence

The following figures were supplied from the maintainer's archive probe. This document does not claim to have rerun the local probe.

| Metric | Reported value |
|---|---:|
| Archives inspected | 111 |
| Map archives discovered | 6 |
| Sectors loaded | 603 / 603 |
| Nodes | 3,172,782 |
| MapItems | 2,376,385 |
| Roads | 146,391 |
| Prefabs | 42,355 |
| Unresolved item references | 1,122 |
| Road endpoint issues | 0 |
| Directed graph edges | **0** |
| Roads included in graph | **0 / 146,391** |
| Unknown direction | 146,029 |
| Graph nodes | 219,737 |
| Weak components | 219,737 |

Additional reported diagnostics:

- road_look definitions: 294
- road_template_variant definitions: 133
- traffic_lane_data definitions: 41
- Prefab navigation: 0 / 42,355 loaded; 0 curves; 0 transitions; 0 physical connectors
- Missing RoadLook lookup keys: 240 unique keys in the supplied JSON analysis
- road.ger1 was present in the inspected definition-key list; road.ger_1 was not.

### What these figures establish

- The archive probe discovered and loaded the reported 603 sectors.
- Road records were counted, but none were included in the reported directed graph.
- The 146,029 unknown-direction count does **not** explain the complete zero: 362 roads are outside that category and are also absent from the graph.
- Prefab navigation was not produced by that probe.
- The 1,122 unresolved item references are not, by themselves, evidence that Road endpoints are invalid; the same report recorded zero Road endpoint issues.

### What these figures do not establish

- They do not identify which exact filter or code path excludes the 362 non-unknown roads.
- They do not prove that decode_token is incorrect or that it is used on the Road token path.
- They do not prove that type_id == 3 is wrong. 0x03 and decimal 3 are the same numeric value.
- They do not prove that a particular road_flags bit means one-way traffic.
- They do not prove that underscore removal or any other lossy name normalization is safe.
- They do not prove that DLC support is absent from every component. The archive probe reported six map archives and 603 loaded sectors.
- The graph-node count is a filtered graph metric; it must not be compared to the full map Node count as if both represented the same population.

## 4. Investigation principles

1. **Trace before changing.** No production code change until the exact failing stage is identified.
2. **Preserve raw values.** Keep original 64-bit tokens, UIDs, names, flags and source locations in diagnostics.
3. **No guessed decoding.** Resolve tokens by a verified algorithm or exact dictionary lookup. Unknown tokens remain explicit unknown values, preferably with a hexadecimal representation.
4. **No lossy normalization.** Do not remove underscores, merge aliases or rewrite names unless equivalence is demonstrated from source definitions and real map references.
5. **Separate topology from permissions.** A Road's existence and endpoint connectivity are separate from direction, access restrictions and routability.
6. **Unknown is not bidirectional.** Never convert unknown direction into two-way access as a fallback.
7. **No fabricated prefab links.** Build prefab transitions only from verified connector/node/curve data.
8. **Keep game data local.** Do not commit .scs archives, extracted proprietary assets, profiles or generated full-map data.
9. **Small evidence gates first.** Use synthetic fixtures, one real sector and a neighbouring-sector cluster before the full 603-sector acceptance run.

## 5. Delivery phases

### Phase 0 — Establish the exact code and data baseline

**Tasks**

- Record repository URL, branch, commit SHA and working-tree status for each codebase involved.
- Identify the exact executable/project that produced the archive probe.
- Identify whether the reported build_road_graph belongs to the Python parser, the .NET probe, or another branch/component.
- Record ETS2 game version, map format version, TruckLib/package versions and archive manifest.
- Preserve the current probe JSON and command/output as local diagnostic artifacts; do not commit proprietary map data.

**Acceptance criteria**

- Every subsequent finding names an exact branch/commit and source path.
- Python and .NET findings are kept separate unless a shared data path is demonstrated.
- The same baseline command can be rerun by the maintainer with the same input manifest.

### Phase 1 — Trace the complete Road lifecycle and account for every Road

**Tasks**

Trace one Road from binary record to graph output:

- Item type identification and serializer/record dispatch.
- Road record boundary and field extraction.
- RoadType token and raw token value.
- Backward and forward Node UIDs.
- Node resolution, including cross-sector references.
- Definition resolution for RoadType, Left/Right Look, Variant and TrafficRule.
- Direction/access classification.
- Every graph inclusion and exclusion condition.
- The exact edge-creation call.

Add diagnostics in a later implementation task, not during this read-only phase. The planned diagnostic model should include stage flags such as:

- recordParsed
- typeRecognized
- endpointsRead
- endpointsResolved
- roadTypeResolved
- leftLookResolved / rightLookResolved
- leftVariantResolved / rightVariantResolved
- trafficRuleResolved
- directionResolved
- includedInDiagnosticGraph
- includedInRoutingGraph

Each Road must also receive one terminal disposition/reason. Stage flags may overlap; terminal reasons must be mutually exclusive so that the total accounts for all 146,391 Road records.

**Acceptance criteria**

- A complete control-flow explanation exists for why a Road is included or excluded.
- The 362 roads outside unknownDirection are individually accounted for.
- The sum of terminal dispositions equals the total Road count.
- No assumption about the cause of zero edges remains unsupported by a source path or reproducible sample.

### Phase 2 — Verify token encoding and definition resolution

**Questions to answer**

- What exactly is stored in each relevant binary token field?
- Is the value a hash, an encoded token, an index, or another representation?
- What is the verified encode/decode behavior for the exact format and library version?
- Is decode_token used on the RoadType path? What other code paths depend on it?
- How do SII unit names and binary references map to one another?
- Does TruckLib expose the same token or resolve it through a definition table?

**Tasks**

- Inspect the implementation and every call site of decode_token.
- Compare its behavior against the exact TruckLib implementation/API and source definitions.
- Use a known real token from a Road record and a known matching definition.
- Test exact matching for road.ger1, ger1, ger_1 and other observed values without merging them.
- Record unresolved values as raw token hex plus source field and sector.

**Acceptance criteria**

- Token semantics are documented with a reproducible real-data example.
- A token lookup either resolves to one exact definition or remains explicitly unresolved.
- No lossy normalization or guessed reverse-hash operation is used.
- Regression tests cover known tokens and unknown tokens.

### Phase 3 — Verify Road binary layout against an independent reader

**Fields to compare**

- Item type ID.
- Common item prefix and Road record size/boundary.
- Road flags and their raw bytes.
- RoadType token.
- Backward Node UID.
- Forward Node UID.
- Cached length.
- Left/Right Look, Variant and TrafficRule fields where exposed.

**Tasks**

- Select representative Road records from a real sector, including at least one road currently classified as known direction and one classified as unknown.
- Compare MapLab's raw field values with TruckLib's deserialized values from the same input.
- Verify ROAD_NODE_UIDS_OFFSET from the actual serializer field order, not from an unverified formula.
- Verify type IDs against the serializer registry and the actual parser dispatch.
- Preserve raw byte offsets in the audit notes.

**Acceptance criteria**

- The same Road produces matching raw/decoded field values in both readers, or every discrepancy is explained.
- Endpoint UIDs match the expected Node references.
- Record boundaries remain exact; no speculative byte scanning or silent skip is introduced.

### Phase 4 — Define topology, direction and routability separately

**Tasks**

- Define separate states for Road geometry/topology, endpoint connectivity, permitted travel direction, vehicle/access restrictions and routability.
- Verify the semantics of Road flags and left/right side fields against TruckLib and real known examples.
- Inspect the 362 non-unknown roads first, then a small representative sample of unknown roads.
- Determine whether a road yields one directed edge, two directed edges, or a diagnostic-only record.
- Preserve GPS-avoid and other restrictions without confusing them with physical connectivity.

**Acceptance criteria**

- Every graph edge has valid endpoint UIDs and an explicit direction/access state.
- One-way and two-way behavior is covered by real golden examples and synthetic tests.
- Unknown direction is never silently treated as bidirectional.
- Diagnostic topology can retain a parsed Road even when it is not yet safe for routing.

### Phase 5 — Prefab references and navigation

**Tasks**

- Trace the Prefab item reader and determine whether its Node UID references are read, retained in DTOs and resolved.
- Separately inspect the .ppd/prefab descriptor loading path and definition-key resolution.
- Add staged counters for prefab records, definition resolution, descriptor open, NavCurves parsed, connector nodes created and transitions created.
- Compare a small number of real prefab descriptors against TruckLib's model/PPD implementation.
- Model physical connectors and transitions explicitly; do not connect all attached nodes indiscriminately.

**Acceptance criteria**

- A selected real Prefab has its attached Node UIDs preserved and validated.
- At least one known descriptor yields verified navigation curves/connectors, or the unsupported format/path is explicitly diagnosed.
- No fabricated transitions or UID collisions are introduced.
- Prefab navigation tests include an intersection/junction and a non-road facility where appropriate.

### Phase 6 — Sector boundaries and DLC validation

**Tasks**

- Confirm which archive-loading component discovers base and DLC archives.
- Confirm definition merge/precedence rules across archives.
- Verify that cross-sector references resolve when adjacent sectors are loaded together.
- Compare diagnostic rates by base/DLC archive and sector.
- Test one vanilla adjacent-sector cluster first, then a cluster crossing a DLC boundary.

**Acceptance criteria**

- Archive discovery, sector loading and definition resolution are reported as separate stages.
- Cross-sector references resolve or produce explicit unresolved-reference diagnostics.
- DLC claims are based on the exact component and test input, not inferred from the Python parser or archive probe alone.

### Phase 7 — Test pyramid and full-map acceptance

**Stage A: Synthetic tests**

- Road with valid backward/forward Nodes.
- One-way and two-way direction cases based on verified semantics.
- Unknown and unresolved tokens.
- Missing endpoint and cross-sector endpoint.
- Prefab with attached nodes and a descriptor with navigation curves.
- Malformed/truncated records and unsupported map versions.

**Stage B: One real sector**

- Compare raw Road fields with TruckLib.
- Require at least one valid graph edge if the sector contains eligible roads.
- Inspect every exclusion reason and endpoint diagnostic.

**Stage C: Adjacent-sector cluster**

- Load a small cluster of neighbouring vanilla sectors.
- Verify cross-sector Node and item references.
- Validate connected components and inspect routes on the map.

**Stage D: DLC sample**

- Add one DLC region and validate archive/definition precedence and sector seams.

**Stage E: Full 603-sector acceptance**

Run only after Stages A–D pass.

Required report:

- Source manifest and version information.
- Counts at every pipeline stage.
- Road disposition totals summing to 146,391 for the same baseline input.
- Valid/invalid endpoint counts.
- Resolved/unresolved definition counts.
- Direction/access classification counts.
- Graph edge counts and connected-component distribution.
- Prefab descriptor/curve/connector/transition counts.
- Base/DLC breakdown.
- Differences from the previous accepted report.

Do not use a target such as “unknown direction below 1%” as an acceptance criterion until the meaning of each classification is proven. Correctness and explainability take priority over an arbitrary percentage.

### Phase 8 — Routing, map UI and telemetry

This phase follows the existing [Navigator Architecture & Delivery Plan](NAVIGATOR_ARCHITECTURE_PLAN.md), not a parallel implementation.

Proceed only after a validated graph exists:

1. Deterministic JSON graph export with lossless UID representation and a manifest.
2. Graph persistence/schema stabilization; SQLite only when justified.
3. A* over directed edges with heading-aware start state and turn constraints.
4. Coordinate transform and spatial index.
5. Interactive map and mouse-based origin/destination selection.
6. Telemetry provider compatibility spike and read-only snapshot validation.
7. Truck-to-edge matching, route progress and rerouting.
8. Separate WPF HUD and main application.

Telemetry, WPF and visual polish must not be used to mask unresolved graph correctness.

## 6. Required invariants

Every accepted graph build must enforce:

- Every emitted edge references two existing graph nodes.
- Every emitted edge has a stable source Road UID and source sector.
- Every Road has exactly one terminal disposition in the diagnostic report.
- Terminal disposition counts sum to the Road input count.
- Direction/access is explicit; unknown is not equivalent to two-way.
- No duplicate graph IDs or silent UID truncation.
- No zero-length or malformed geometry without an explicit diagnostic.
- No invented prefab connector or road transition.
- Graph output is deterministic for the same source manifest and compiler version.
- Full-map output records game version, map format, archive manifest, parser/library versions and graph schema version.

## 7. External reference policy

Use external projects for independently verified behavior, not as unquestioned sources of truth:

- **TruckLib:** primary reference for binary deserialization, Road/Node structures, token handling, HashFS and prefab descriptor APIs. Pin the exact version and account for its alpha/breaking-change status.
- **truckermudgeon/maps:** independent reference for SII parsing, road-field interpretation and geometry/export comparison.
- **MapExporter:** secondary comparison for exported road and prefab-navigation data. Verify the exact code path before adopting any behavior.

Do not copy GPL-licensed source into this repository without a deliberate license review. Existing architecture-plan licensing notes remain applicable.

## 8. Immediate next task

Run the focused 2×2 adjacent-sector probe against the maintainer's installed ETS2 data using the command in [ROAD_GRAPH_FORENSIC_FINDINGS.md](ROAD_GRAPH_FORENSIC_FINDINGS.md).

Review these fields before expanding the test area:

1. `RoadDirectionCounts` and `RoadDirectionUnknownReasonCounts`.
2. Direction-resolution examples, including raw RoadLook values and resolved definition keys.
3. `RoadDispositionCounts`, which must sum exactly to the number of Road items in the selected cluster.
4. Directed edge count and connected-component distribution.
5. Prefab definition-key matches, missing definitions, missing PPD descriptors, curves and physical connectors.

If the cluster still produces no valid edges, use the emitted examples to isolate the remaining lookup or lane-resolution stage. Do not run the full 603-sector acceptance scan until the cluster result is understood.

The GitHub-hosted CI cannot access the installed game archives. The local probe output is therefore the required next evidence gate, not an optional performance check.

## 9. Completion definition

This recovery plan is complete only when:

- The zero-edge cause is demonstrated by code path and reproducible input.
- A real Road produces a valid, correctly directed edge.
- A neighbouring-sector cluster compiles into a validated graph.
- Prefab navigation and DLC behavior have explicit test evidence or documented limitations.
- The full 603-sector run produces an explainable, reproducible validation report.
- The resulting graph can safely become the input to the routing and telemetry milestones in the Navigator architecture plan.
