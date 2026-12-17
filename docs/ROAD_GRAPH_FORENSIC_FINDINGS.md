# Road Graph Forensic Findings

**Date:** 2026-12-17  
**Status:** Phase 0 and Phase 1 findings from repository inspection and the maintainer-supplied archive probe JSON  
**Related:** [Recovery plan](ROAD_GRAPH_RECOVERY_PLAN.md) · [Navigator architecture](NAVIGATOR_ARCHITECTURE_PLAN.md)

## Executive result

The reported zero-edge graph is not caused by invalid Road endpoints or by the 362 roads outside the unknown-direction count.

The supplied report records:

- 146,391 Road items.
- 146,391 Road direction classifications as Unknown.
- 362 roads excluded by the intentional GPS-avoid filter.
- 146,029 roads excluded because direction is Unknown.
- 0 directed edges.
- 0 Road endpoint-reference issues.
- 0 missing Node UIDs.

The accounting is exact:

\`146,391 = 362 GPS-avoid + 146,029 unknown-direction\`

The earlier hypothesis that the remaining 362 roads must be failing a second hidden graph filter is disproved by the report: those 362 are explicitly counted as GPS-avoid roads.

## 1. Code path

The inspected .NET branch contains this path:

1. \`Program.Main\` dispatches \`--probe-archive-map\` to \`ArchiveMapProbe.Run\`.
2. \`ArchiveMapProbe.Run\` opens the game archives and loads the selected map sectors through TruckLib.
3. It collects \`Road\` objects from \`map.MapItems\`.
4. \`RoadDirectionCatalog.Load(assetLoader)\` loads SII road-look, template-variant and traffic-lane definitions.
5. Each Road becomes a \`NavigationRoad\`; its direction is obtained from \`roadDirectionCatalog.Resolve(road)\`.
6. \`NavigationGraphCompiler.Build(routeNodes, routeRoads)\` filters roads and creates directed arcs only for ForwardOnly, ReverseOnly or Bidirectional directions.

The graph compiler's relevant terminal filters are:

- duplicate Road UID;
- GPS-avoid (unless explicitly included);
- null endpoint;
- invalid/non-positive length;
- self-loop;
- endpoint missing from graph input;
- Closed direction;
- Unknown/unsupported direction.

For the supplied full-map report, the only aggregate Road exclusions reported by the compiler are 362 GPS-avoid and 146,029 unknown-direction. The compiler has no eligible directed Road to emit.

## 2. Direction-resolution evidence

The supplied JSON reports:

\`RoadDirectionCounts = { Unknown: 146391 }\`

The recorded unknown-reason counters are:

- \`road_look_left_missing = 136540\`
- \`road_look_right_missing = 136540\`
- \`traffic_rule_right = 9691\`
- \`traffic_rule_left = 1875\`

These are per-side/reason counters, not mutually exclusive terminal dispositions. They must not be added together.

The current repository implementation previously treated any non-empty `RoadSide.TrafficRule` as an unresolved direction blocker. That was too conservative: TruckLib documents this field as a unit name for a traffic-rule variant, while SCS defines lane access through the `traffic_lane_data` entries referenced by road looks. The resolver now preserves left/right TrafficRule values in diagnostics without treating their mere presence as a one-way or access restriction.

The resolver still requires both side road-look definitions to resolve before classifying lanes. That remains deliberately conservative until a real sample proves the correct fallback for a missing side look.

The report's definition list contains \`road.ger1\`, but not \`road.ger_1\`. Its sample Road has \`RoadType=ger1\`, an empty Left.Look and \`Right.Look=ger_1\`. Therefore:

- A short lookup key such as \`ger1\` does not currently match the fully qualified SII unit key \`road.ger1\` unless a verified prefix-resolution step is added.
- \`ger_1\` is a distinct observed value. There is no \`road.ger_1\` key in the inspected definition list. It must not be aliased to \`ger1\`.
- A safe resolver may try the exact key first, then try the exact namespace-qualified key only if that exact key exists. It must preserve the raw key and must not strip underscores or otherwise rewrite names.

This is strong evidence of a namespace-resolution defect for keys such as \`ger1\`; it is not proof that every missing side look can be repaired by prefixing \`road.\`.

## 3. Prefab definition-resolution evidence

The supplied report records:

- 42,355 Prefab map items.
- 3,558 \`prefab_model\` SII units loaded.
- 3,558 definition keys retained.
- 0 Prefab model keys matched.
- 42,355 missing model lookups.
- 0 PPD curves, transitions or physical connectors.

The sample missing model values include short numeric-looking values such as \`105\`, \`72\` and \`100\`.

The repository implementation currently performs a direct lookup:

- map side: \`Normalize(prefab.Model)\`;
- definition side: \`unit.Name\`;
- lookup: \`definitions.TryGetValue(modelName, ...)\`.

This proves the direct key lookup fails for the supplied map. It does not yet prove whether the correct bridge is a namespace prefix, a token-table decode, or another TruckLib API. Do not invent a name conversion. The next test must inspect one raw Prefab.Model token and the matching \`prefab_model\` SII unit using the exact TruckLib 0.5.4 types.

## 4. What is already ruled out

For this run, the supplied evidence does not support these as the primary cause of zero Road edges:

- missing Road endpoint UIDs;
- missing Node UIDs;
- broken Road-to-Node endpoint references;
- the 1,122 unresolved Node item links;
- failure to discover the six map archives;
- failure to load the 603 sectors;
- the 362 GPS-avoid roads being an unexplained second filter.

The unresolved item references are still worth tracking, but they are not the current zero-edge cause.

## 5. Corrected next implementation sequence

1. Add a lossless, exact-first namespace-qualified lookup for RoadLook definitions. Never rewrite \`ger_1\` to \`ger1\`.
2. Add per-Road direction-resolution diagnostics with separate stages: raw token, normalized display value, exact key hit, qualified key hit, selected definition, lane lookup and final direction.
3. Parse TrafficRule variants only after their semantics and definition sources are verified. Until then, Unknown is safer than inventing access.
4. Inspect one Prefab.Model token and one matching \`prefab_model\` unit using TruckLib 0.5.4; implement only a proven exact mapping.
5. Add focused tests for exact-key precedence, qualified-key fallback, unresolved names and underscore preservation.
6. Re-run a small vanilla sector cluster first. Compare the report to the current baseline before considering the full 603-sector scan.

## 6. Environment-dependent work

The GitHub-hosted environment cannot read the maintainer's local ETS2 installation or execute the Windows archive probe against it. Therefore this report uses the supplied archive JSON and source inspection; it does not claim a new local full-map scan.

The following acceptance checks still require a run on the maintainer's Windows machine:

- verify the corrected direction resolver against the installed archive set;
- verify the Prefab.Model mapping and PPD lookup against real game data;
- verify PPD/world transform alignment and physical connector mapping;
- verify real routes across adjacent sectors and a DLC boundary;
- perform the full 603-sector acceptance scan after the smaller gates pass.

## 7. Focused real-sector validation command

The probe now accepts an explicit sector cluster, so the first post-fix check does not need to reload all 603 sectors.

The supplied unresolved-reference examples include Roads around sectors `(1,-15)`, `(2,-15)`, `(1,-14)` and `(2,-14)`. These form a small adjacent 2×2 test cluster:

```powershell
Set-Location D:\ETS2_MapLab
$ets2 = "C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2"

dotnet run --project .\src\dotnet\ETS2.Navigator.TruckLibProbe\ETS2.Navigator.TruckLibProbe.csproj -c Release -- `
  --probe-archive-map-cluster "$ets2" 1 -15 2 -15 1 -14 2 -14
```

The report should be compared with the same cluster before and after the resolver change. Check:

- Road direction counts and per-reason counts;
- exact versus namespace-qualified RoadLook matches in the example records;
- Road terminal disposition counts, which must sum to the cluster's Road count;
- graph edge count and connected components;
- Prefab definition keys, matched model keys, missing definitions and PPD descriptor counts.

Only after this cluster is understood should a larger region or the full 603-sector acceptance run be executed.
## 8. Token-format correction

A separate audit claim stated that TruckLib/SCS map tokens are FNV hashes and that the project's base-N `decode_token` algorithm is therefore invalid. That claim is incorrect.

TruckLib documents `Token` as a packed string type that stores up to 12 characters from a limited character set in 8 bytes. Its API exposes both `StringToToken` and `TokenToString`. This is distinct from HashFS archive path hashes (CityHash64), which are not reversible.

Consequences:

- Do not replace token decoding with an FNV-hash lookup strategy.
- Verify the Python `decode_token` implementation against TruckLib's `TokenToString` / `StringToToken` behavior and known test vectors before changing it.
- Keep HashFS path hashes and SCS map `Token` values as separate concepts.

TruckLib reference: https://sk-zk.github.io/trucklib/master/api/TruckLib.Token.html

## 9. Definition namespaces verified from SCS examples

The lookup namespaces are not interchangeable with SII class names:

- Road look unit names use the `road.` namespace (the supplied JSON contains `road.ger1`).
- Road template variant references are actual unit names such as `.tmpl_var.road.template0`; resolve these by exact unit name, not by inventing a `road_template_variant.` prefix.
- Traffic lane references are actual unit names such as `traffic_lane.road.local`; resolve them exactly, not by inventing a `traffic_lane_data.` prefix.
- Prefab model definitions use unit names such as `prefab.d_port_sf`; the map item's Prefab.Model is documented as the unit name defined in `/def/world/prefab.sii`. An exact-first `prefab.` fallback is safe only when that exact unit key exists.

SCS references:
- https://modding.scssoft.com/wiki/Games/ETS2/Modding_guides/1.30
- https://sk-zk.github.io/trucklib/master/api/TruckLib.ScsMap.Prefab.html
- https://sk-zk.github.io/trucklib/master/api/TruckLib.Token.html

