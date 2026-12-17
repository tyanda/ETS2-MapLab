# ETS2 Navigator — Architecture & Delivery Plan

**Status:** Proposed architecture, approved direction for the next implementation stage  
**Date:** 2026-12-14  
**Repository:** [tyanda/ETS2-MapLab](https://github.com/tyanda/ETS2-MapLab)  
**Working product name:** ETS2 Navigator (name can be changed independently)

---

## 1. Executive decision

Build a native Windows navigation application around a C#/.NET 10 core.

The project will use existing open-source work as verified dependencies, format references and behavioural references. It will not become a fork of TruckNav-Sim, and it will not copy its UI or entire routing implementation.

### Accepted direction

| Area | Decision |
|---|---|
| Map loading | TruckLib, behind a project-owned adapter |
| Map research | Existing Python MapLab tools remain available for independent checks |
| Independent map comparison | truckermudgeon/maps, as a validation/export reference |
| Road graph | Project-owned graph compiler and data model |
| Routing | Project-owned C# routing engine, informed by public algorithm research |
| Telemetry | Read-only adapter for a version-checked SCS telemetry shared-memory provider |
| Desktop UI | WPF on .NET 10 |
| Game HUD | Separate transparent WPF window; no Mica on this window |
| Graph persistence | Versioned JSON for early inspection; SQLite after the schema stabilizes |
| Initial target | Vanilla ETS2, one test area, then neighbouring sectors |
| First delivery | A locally testable route from live truck position to a selected destination |

### Why this direction

TruckLib already provides map deserialization and typed map objects. Its Map model exposes map items and Nodes, and its Road model inherits the polyline structure with backward/forward Nodes and cached length. This removes much of the low-level binary work, while leaving graph correctness, company-yard access, routing costs, telemetry integration and UX under our control.

TruckLib currently documents map format 907 and game versions 1.59–1.62. Its repository targets .NET 10 and warns that the project remains alpha and can introduce breaking changes. These are compatibility facts to verify against the exact installed game build, not a promise that every modded map will load correctly.

---

## 2. Goals and non-goals

### Goals

1. Load ETS2 map metadata and selected sectors without modifying game files.
2. Extract Road, Prefab, Node, Company and relevant definition data into a stable internal model.
3. Compile a directed, validated road graph with geometry and routing attributes.
4. Calculate routes with road direction, turn constraints, ferries, road classes and DLC availability.
5. Match the live truck position and heading to a valid road edge.
6. Handle company yards through explicit yard/gate connectors rather than an arbitrary nearest-node snap.
7. Display navigation in a native Windows application and a separate in-game HUD.
8. Keep map extraction, routing, telemetry and UI independently testable.
9. Preserve a clear audit trail for data sources, parser/library versions and generated graph versions.

### Non-goals for the first MVP

- Editing or saving changes into the original game map.
- Replacing the ETS2 in-game navigation UI.
- Perfect navigation across every official DLC and every map mod from day one.
- ATS support before the ETS2 pipeline is proven.
- Online accounts, cloud sync, mobile applications or multiplayer features.
- Drawing a perspective-correct route directly onto the 3D game world. The first HUD will show a 2D mini-map/navigation panel over the game window.
- Importing or redistributing proprietary game archives or extracted game assets.

---

## 3. Verified reference components

### 3.1 TruckLib — primary map reader

Repository: [sk-zk/TruckLib](https://github.com/sk-zk/TruckLib)  
Package: [NuGet — TruckLib](https://www.nuget.org/packages/TruckLib/)  
API documentation: [TruckLib API](https://sk-zk.github.io/trucklib/master/)

Verified capabilities from the project documentation and source:

- C# library for ETS2/ATS map creation, editing and deserialization.
- Reads the .mbd map format and sector files.
- Includes HashFS support for .scs archives.
- Includes SII and model/prefab-descriptor support through companion packages.
- Map exposes a collection of Nodes and MapItems.
- Road inherits PolylineItem, which exposes the backward Node, forward Node, connected items and cached length.
- Prefab exposes its model and attached Nodes.
- Map loading resolves cross-item references after sector loading.

Known limitations relevant to this project:

- Current README documents format 907 / ETS2 1.59–1.62.
- The project describes itself as perpetual alpha; breaking changes are possible.
- Prefab handling is explicitly listed among areas that may have unexpected issues.
- External seasonal map data is not supported.
- TruckLib does not calculate item bounding boxes automatically on load.

**Integration rule:** all TruckLib calls belong in MapData.TruckLib. Other projects consume our own DTOs and domain interfaces, not TruckLib types directly. This isolates the rest of the application from upstream API changes.

### 3.2 TruckNav-Sim — routing behaviour reference

Repository: [Rares-Muntean/TruckNav-Sim](https://github.com/Rares-Muntean/TruckNav-Sim)

Files inspected:

- app/assets/utils/routing/algorithm.ts
- app/assets/utils/routing/routeExecution.ts
- app/assets/utils/routing/routeStats.ts
- app/workers/route.worker.ts
- app/composables/GraphSystem.ts
- app/composables/EtsTelemetry.ts
- app/composables/GraphSystem.ts

Useful behaviours to study and independently test:

- A* search with costs attached to directed graph edges.
- Turn-angle penalties and U-turn prevention.
- Ferry handling and ferry grace logic.
- Road-tier-dependent route preferences.
- DLC filtering.
- Spatial indexing for nearby nodes.
- Truck position matching using position and heading.
- Yard polygons and yard-specific start/stop handling.
- Separate binary graph and geometry buffers.
- Multi-stop routing and route statistics.

Important limitations acknowledged by its own README:

- The project remains a work in progress.
- Routing can fail when the truck is deep inside a company yard.
- The author reports remaining map gaps, disconnected roads and illegal U-turns.
- Its road graph required substantial QGIS and scripting work.

**Integration rule:** use this project as a behavioural reference and test-case source. Do not assume its current graph is a clean or complete source dataset. Do not copy its GPL-3.0 source into this repository until the project's distribution/licensing model has been reviewed.

### 3.3 truckermudgeon/maps — independent comparison tool

Repository: [truckermudgeon/maps](https://github.com/truckermudgeon/maps)

Use it to:

- Independently inspect extracted map definitions and visual output.
- Compare road, prefab and map geometry interpretations.
- Generate reference JSON/PNG and GeoJSON/PMTiles outputs where supported.
- Identify discrepancies between our graph and another implementation.

Do not treat its exported road data as a ready-to-use routing graph without validation. Its documentation notes limitations in road geometry and intersections, and it is not itself the routing engine.

### 3.4 SCS telemetry shared-memory provider

Reference repository: [RenCloud/scs-sdk-plugin](https://github.com/RenCloud/scs-sdk-plugin)  
Upstream project: [nlhans/ets2-sdk-plugin](https://github.com/nlhans/ets2-sdk-plugin)

The inspected RenCloud fork describes a memory-mapped telemetry stream and the Windows mapping name Local\SCSTelemetry. Its source declares a shared-memory region of 32 KiB and exposes plugin revision and game/telemetry version fields.

**Compatibility warning:** the fork's README contains an old game-support table and says the branch must be built manually. Its source age and current ETS2 compatibility must be checked before using it with a modern game build. Do not install an old binary merely because the shared-memory mechanism is known.

**Integration rule:** the application reads telemetry only. It never writes to the shared-memory map. A provider is accepted only after a live test confirms plugin revision, game identity, telemetry version and valid coordinates on the installed ETS2 build.

---

## 4. Target architecture

The solution is divided into layers with explicit boundaries.

~~~text
ETS2MapLab.sln
│
├── src/
│   └── dotnet/
│       ├── ETS2.Navigator.Domain/
│       ├── ETS2.Navigator.MapData/
│       ├── ETS2.Navigator.MapData.TruckLib/
│       ├── ETS2.Navigator.Graph/
│       ├── ETS2.Navigator.Routing/
│       ├── ETS2.Navigator.Telemetry/
│       ├── ETS2.Navigator.Navigation/
│       ├── ETS2.Navigator.Persistence/
│       ├── ETS2.Navigator.App/
│       └── ETS2.Navigator.Hud/
│
├── src/ets2_maplab/                 # Existing Python research tools
├── tests/
│   ├── Python tests
│   └── dotnet/
│       ├── Domain.Tests/
│       ├── Graph.Tests/
│       ├── Routing.Tests/
│       ├── Telemetry.Tests/
│       └── Integration.Tests/
│
└── docs/
    ├── FORMAT_RESEARCH.md
    ├── ITEM_SERIALIZER_COVERAGE.md
    └── NAVIGATOR_ARCHITECTURE_PLAN.md
~~~

### 4.1 Domain

Contains stable, game-independent concepts:

- MapNode
- RoadSegment
- RoadGeometry
- PrefabConnector
- CompanyLocation
- YardAccessPoint
- DirectedRoadEdge
- RoadRestriction
- MapSector
- MapBuildManifest
- RouteRequest
- CalculatedRoute
- TruckSnapshot
- NavigationState

Use ulong in C# for game UIDs. Never convert a game UID to a JavaScript number or a signed SQLite INTEGER without an explicit lossless encoding.

### 4.2 MapData and MapData.TruckLib

MapData defines interfaces and extraction DTOs. MapData.TruckLib implements them using TruckLib.

Responsibilities:

1. Open a map from an .mbd file or a sector directory.
2. Load an explicitly selected set of sectors.
3. Read MapItems and Nodes after TruckLib resolves references.
4. Extract Road and Prefab objects and the properties required by routing.
5. Extract relevant Company and definition references.
6. Record missing or unresolved references.
7. Return immutable DTOs to the rest of the solution.
8. Never call map-save APIs in the navigation read path.

Start with a small cluster of adjacent sectors, not an arbitrary isolated sector. TruckLib resolves references across the loaded map, so a Road or Node can refer to an item outside the first sector. An isolated-sector test may therefore report unresolved references that are actually in a neighbouring sector.

### 4.3 Graph compiler

Converts extracted map data into a normalized navigation graph.

Responsibilities:

- Validate Node and item UIDs.
- Resolve Road endpoints.
- Preserve direction and connection semantics.
- Include Prefab node connectors and junction relationships.
- Build the road geometry associated with every graph edge.
- Apply road restrictions and vehicle access flags.
- Attach road class, GPS-avoid flags and DLC requirements.
- Detect disconnected components, dangling references and suspicious zero-length edges.
- Produce deterministic graph output and a validation report.

A Road item must not automatically become two-way merely because it has two endpoints. Directionality must be derived from the map's Node/item relationships and verified against real examples.

### 4.4 Routing engine

First version: A* over a directed graph.

Minimum route cost model:

~~~text
edgeCost =
    travelTime
  + turnPenalty
  + restrictionPenalty
  + ferryCost
  + preferenceAdjustment
~~~

Required route profiles:

- Fastest: minimize estimated travel time.
- Shortest: minimize distance.
- Scenic: prefer selected lower-class roads, while preserving valid access.

Do not use arbitrary constants as if they were real travel-time data. Each speed profile and penalty must have a documented source or a tunable configuration value.

Routing state must include the incoming edge or incoming heading whenever the next transition cost depends on the previous road. A plain node-only shortest-path state is insufficient for reliable turn penalties.

The heuristic must not overestimate remaining cost for the selected cost model. Begin with a conservative straight-line lower bound and add more advanced estimates only after tests.

### 4.5 Telemetry

The Telemetry project exposes a provider-independent interface:

- StartAsync / StopAsync
- Connection state
- Game identity and version
- Plugin revision and telemetry version
- Truck world position
- Truck heading
- Speed
- Game pause state
- Timestamp / sample sequence

The shared-memory implementation is isolated in a provider adapter.

Reader rules:

- Check that the mapping exists and has the expected size.
- Validate plugin revision and supported game telemetry version.
- Read a consistent snapshot; do not expose partially updated fields.
- Reject non-finite coordinates, impossible values and stale timestamps.
- Handle game pause, game exit, plugin restart and mapping disappearance.
- Dispose handles cleanly.
- Never write into telemetry memory.

Polling at 100 ms is an initial target, not a contractual SDK update rate. Tune the reader after observing actual timestamps and CPU use.

### 4.6 Navigation orchestration

Connects graph, routing and telemetry.

Responsibilities:

1. Determine whether the truck snapshot is fresh and valid.
2. Convert game coordinates into the map's world-coordinate system.
3. Find candidate nearby road edges using a spatial index.
4. Score candidates using distance and truck heading.
5. Snap the vehicle to a valid directed edge.
6. If inside a company yard, resolve a known yard/gate connector.
7. Recalculate only when needed: truck leaves the current route corridor, route is blocked, target changes or map data changes.
8. Produce manoeuvres, distance, ETA and route progress.

Never snap the truck to an arbitrary nearest Node with no maximum distance, direction check or access validation.

### 4.7 Persistence

Use JSON during initial graph development because it is easy to inspect and diff.

Move to SQLite only after the graph DTO schema is stable. A future database should contain:

- Metadata and schema version.
- Game/map format version.
- Source map and sector manifest.
- Node table.
- Road edge table.
- Geometry table.
- Prefab connectors.
- Company and yard access data.
- Validation diagnostics.

UID storage rule:

- C# domain: ulong.
- JSON: fixed-width hexadecimal string, for example "0x002935DE09602E99".
- SQLite: 8-byte BLOB or fixed-width hexadecimal TEXT.

Do not use JavaScript numeric IDs for full-width u64 values; JavaScript Number cannot represent every 64-bit integer exactly.

Every graph build must record source game version, map format version, selected sectors, source hashes, TruckLib version, graph schema version and compiler version.

---

## 5. Data pipeline

~~~text
ETS2 installation / local map files
              │
              ▼
       TruckLib Map Reader
              │
              ▼
     Typed extraction DTOs
       Road / Node / Prefab
       Company / definitions
              │
              ▼
        Graph compiler
     topology + restrictions
       geometry + diagnostics
              │
              ▼
       Validated graph
          JSON first
        SQLite later
              │
              ▼
         A* Router  ◄──── Telemetry Reader
              │                   │
              └─────────┬─────────┘
                        ▼
                Navigation State
                        │
              ┌─────────┴─────────┐
              ▼                   ▼
        WPF Application       WPF HUD
        Mica / map UI       transparent overlay
~~~

### Coordinate systems

Keep three coordinate domains explicit:

1. ETS2 world coordinates: game X/Y/Z.
2. Map display coordinates: projected 2D coordinates used by the map renderer.
3. WGS84 longitude/latitude: only for interoperability with external geographic maps.

Use a dedicated coordinate-transform service. Never scatter coordinate conversion formulas across UI and routing code.

TruckNav-Sim's converter can be studied as a reference, but must not be copied without a licensing review. Validate our own transform against several known map landmarks, including distant points and different latitudes. A single landmark is not enough to prove the projection is correct.

The first route display is a 2D mini-map using map coordinates. A line drawn on a transparent window is not automatically aligned with the 3D road surface visible inside the game. Perspective projection onto the game world is explicitly outside the MVP.

---

## 6. UI and HUD plan

### 6.1 Main application

Technology: WPF, target framework net10.0-windows.

Main window responsibilities:

- Map preview and route selection.
- Destination search.
- Route profile selection.
- Telemetry connection status.
- Current truck and job summary.
- Graph/map version information.
- Settings and diagnostics.
- Map build/import management.

Visual direction:

- Dark neutral surface.
- Restrained cyan/purple accent only for active navigation states.
- Comfortable density.
- Minimal chrome and clear hierarchy.
- Mica as an optional Windows 11 system backdrop where supported.
- No dependency on transparency for the main window.

Mica must be treated as a system backdrop, not as a transparent window effect.

### 6.2 Game HUD

The HUD is a separate top-level window with a transparent background.

Initial contents:

- Compact mini-map.
- Current road and next manoeuvre.
- Distance to next turn.
- Route remaining distance and ETA.
- Telemetry connection indicator.

Window behaviour:

- Optional topmost mode.
- Configurable position and scale.
- Multi-monitor and DPI-aware.
- Explicit click-through/input mode.
- Hide or suspend when the game is not active, according to user settings.
- Clean shutdown and no orphan processes.

The transparent HUD must not try to use Mica. A WPF window using AllowsTransparency is a different rendering path from a DWM Mica-backed main window.

Test the HUD in ETS2 windowed and borderless modes first. Exclusive fullscreen, HDR, overlays and multi-monitor behaviour must be tested separately. Do not promise 60 FPS until measured on the target PC.

---

## 7. Repository and project conventions

### Keep the existing Python project

The Python parser remains useful for:

- Format research.
- Byte-level diagnostics.
- Reproducible sample inspection.
- Independent comparison with TruckLib.
- Regression fixtures for previously observed binary fields.

It is not the production map-reader dependency once the C# adapter is validated.

### New .NET solution

Create the .NET solution under src/dotnet so the existing Python package and its tests remain undisturbed.

All third-party library references are pinned to explicit versions. Do not float dependency versions on every build.

### Data safety

- Original .scs archives remain read-only.
- Extracted game assets stay local and ignored by Git.
- No proprietary map sectors, binary assets or save data are committed.
- Synthetic fixtures are allowed.
- Test manifests may contain filenames, versions and SHA-256 hashes, but not copied game assets.
- Generated graphs stay under ignored local output folders unless a small synthetic fixture is used.

---

## 8. Delivery phases and acceptance criteria

Estimates are sequencing guides, not delivery promises. A phase is complete only when its acceptance criteria pass.

### Phase 0 — Baseline and compatibility spike

Work:

- Record installed ETS2 version and map format version.
- Confirm installed .NET SDK and WPF targeting support.
- Pin a TruckLib package version.
- Create a minimal .NET console probe.
- Open the map metadata and a small cluster of vanilla sectors.
- Record exceptions, unresolved references and object counts.

Acceptance:

- The probe loads without modifying the source map.
- Map version and game ID are reported.
- Loaded sector count is explicit.
- Road, Prefab and Node counts are reported.
- Cross-sector references are either resolved or listed with their UIDs.
- The same run is reproducible with the same input manifest.

### Phase 1 — TruckLib extraction adapter

Work:

- Add MapData contracts.
- Implement MapData.TruckLib.
- Extract Road endpoints, cached lengths, RoadType and relevant flags.
- Extract Prefab node lists and model identifiers.
- Extract Company references and the minimum definition data needed to identify destinations.
- Keep source TruckLib objects inside the adapter.

Acceptance:

- DTO output is deterministic.
- Every exported Road endpoint refers to an extracted Node or produces an explicit diagnostic.
- Prefab connector nodes are represented.
- No TruckLib type leaks into Domain, Graph or Routing.
- Source files remain unchanged.

### Phase 2 — Graph compiler and validation

Work:

- Define stable graph DTOs.
- Compile directed edges and associated geometry.
- Resolve Prefab connectors and junction topology.
- Add access restrictions, DLC metadata and road classes where supported by source data.
- Add graph diagnostics and a deterministic JSON export.

Acceptance:

- Every edge has valid endpoints.
- No duplicate IDs.
- Every geometry range is within its buffer.
- Directionality is explicit.
- Disconnected components and dangling connections are reported.
- A graph can be loaded again and produce the same validation summary.
- JSON uses lossless UID strings.

### Phase 3 — Coordinate and spatial services

Work:

- Implement game-world coordinate normalization.
- Implement display projection separately.
- Implement nearest-edge search using a spatial index.
- Calibrate against multiple known landmarks.

Acceptance:

- Coordinate round-trip tests pass within documented tolerances.
- Known landmarks render in their expected relative positions.
- Nearby-edge queries return stable results.
- No silent coordinate-system mixing is permitted.

### Phase 4 — Initial route engine

Work:

- Implement A* over directed edges.
- Add fastest and shortest profiles.
- Add heading-aware start state and turn penalties.
- Add route reconstruction with geometry.
- Add route validation and deterministic test graphs.

Acceptance:

- Unit tests cover straight routes, branches, one-way edges, U-turn rejection, disconnected components and invalid targets.
- A* does not return a route through forbidden edges.
- Costs and route lengths are internally consistent.
- The first real-world route across the test sector cluster is valid when inspected on the map.

### Phase 5 — Telemetry reader

Work:

- Verify the chosen plugin/provider against the installed game version.
- Implement shared-memory reader behind ITelemetryProvider.
- Add revision/version checks and snapshot consistency.
- Add reconnect, pause and game-exit handling.

Acceptance:

- Live truck position and heading are read in ETS2.
- Stale or invalid samples are rejected.
- Game exit and plugin restart do not crash the application.
- Reader can run for an extended session without leaking handles.
- No telemetry writes are performed.

### Phase 6 — Navigation and company-yard access

Work:

- Match live truck position to candidate edges using distance and heading.
- Build explicit company/yard access connectors.
- Match destination company to the correct access point.
- Add rerouting thresholds and route corridor handling.

Acceptance:

- Truck can be matched on an ordinary road.
- Truck can be matched at the entrance of a test company.
- A route can start inside a supported company yard without selecting an unrelated road.
- Ambiguous or unsupported yard states return a clear diagnostic instead of a false route.
- Rerouting does not repeatedly oscillate between nearby edges.

### Phase 7 — WPF application and HUD

Work:

- Create the main WPF application.
- Implement the dark design system and map/route screens.
- Add optional Mica backdrop.
- Create the separate transparent HUD.
- Add DPI, multi-monitor, focus and shutdown handling.

Acceptance:

- Main window and HUD run as separate windows.
- Main window uses Mica only where supported.
- HUD transparency is independent of the main window backdrop.
- HUD does not steal keyboard input in click-through mode.
- Overlay remains positioned correctly after resolution and monitor changes.
- Rendering and CPU usage are measured on the target PC.

### Phase 8 — Broader map coverage and hardening

Work:

- Load additional official DLC sectors.
- Validate sector-boundary connections.
- Add mod-map detection and compatibility reporting.
- Review route quality and graph defects.
- Consider SQLite cache and incremental graph rebuild.
- Evaluate ATS only after ETS2 is stable.

Acceptance:

- Graph compilation scales to the selected map scope.
- Sector seams are tested explicitly.
- Map format and dependency versions are reported.
- Unsupported map mods fail visibly, not silently.
- Performance has a recorded baseline.

---

## 9. MVP boundary

The first MVP is not “all of Europe with perfect navigation”.

The first MVP is:

1. Load a small cluster of vanilla ETS2 sectors using TruckLib.
2. Extract Road, Prefab and Node data.
3. Produce a validated directed graph.
4. Draw the test area and one calculated route in the WPF app.
5. Read the truck position from a verified telemetry provider.
6. Match the truck to the graph and update route progress.
7. Show a compact transparent HUD with a 2D mini-map and next manoeuvre.

Company-yard routing is a dedicated acceptance milestone, not something to declare solved because the nearest road node happens to be close.

---

## 10. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| TruckLib alpha/API changes | Build or extraction regressions | Pin version; isolate adapter; retain Python byte-level tests |
| Map format differs from expected build | Failed or incorrect load | Verify game/map versions; keep local test manifests |
| Cross-sector references | Missing graph links | Load neighbouring sectors; validate references after map load |
| Prefab topology is incomplete | Routes stop at junctions | Model Prefab connectors explicitly; test real junctions |
| Company yard has no clean road connection | Start/destination snapping fails | Add yard polygons and explicit access connectors |
| Telemetry plugin is too old | No live truck data | Check plugin revision and SDK version before adoption |
| Coordinate transform is wrong | Route/map misalignment | Landmark-based tests in multiple regions |
| Graph is treated as bidirectional | Illegal or impossible routes | Derive permitted direction from map semantics |
| Large map graph consumes memory | Slow startup or route calculations | Spatial indexes, compact buffers and later SQLite cache |
| Transparent overlay behaves differently in game modes | HUD disappears or steals focus | Test windowed/borderless first; isolate overlay window |
| GPL license incompatibility | Distribution obligations or incompatible combined work | Do not copy GPL source; review dependency and distribution model before release |

---

## 11. Licensing and redistribution policy

Current reference licenses observed in their repositories:

| Project | License | Planned use |
|---|---|---|
| TruckLib | GPL-2.0 | Package dependency candidate; distribution review required |
| TruckNav-Sim | GPL-3.0 | Behavioural reference only; no source copying planned |
| truckermudgeon/maps | GPL-3.0 | Independent validation tool/reference |
| RenCloud/scs-sdk-plugin | MIT | Telemetry provider candidate; compatibility must be tested |

GPL-2.0-only and GPL-3.0-only code must not be combined into one distributed derivative work without resolving license compatibility. A NuGet dependency is not automatically a licensing exemption.

Before public binary distribution:

1. Confirm the exact TruckLib package license and dependency chain.
2. Decide whether this product will be private, GPL-compatible open source, or distributed under another model.
3. Review whether the selected telemetry provider is bundled or independently installed.
4. Preserve copyright and license notices.
5. Do not redistribute proprietary ETS2 data or extracted assets.

This is an engineering compliance checklist, not legal advice.

---

## 12. Engineering quality gates

Every phase must preserve these rules:

- Nullable reference types enabled in new C# projects.
- Treat compiler warnings as errors after the first stable build.
- Unit tests for graph, routing, coordinate transforms and telemetry decoding.
- Integration tests against local game files are opt-in and never require committing those files.
- All binary reads are bounded and version-aware.
- All external references are validated before route compilation.
- Every generated graph carries a manifest.
- No hidden fallback that silently invents a road connection.
- No write access to original map archives in the navigation pipeline.
- Logs distinguish information, warnings and data-integrity errors.
- Failures include the affected sector, UID and source where possible.

---

## 13. Current implementation state and next task

### Completed

- Phase 0 compatibility spike: the user confirmed that TruckLib 0.5.4 loads all 603 discovered vanilla sectors from the six archives exposing /map/europe.
- Archive and sector diagnostics are retained in ETS2.Navigator.TruckLibProbe. The probe does not modify game archives.
- A separate ETS2.Navigator.Routing library compiles directed Road edges from Road.Node to Road.ForwardNode.
- The first route cost is minimum cached Road length in metres. Roads carrying TruckLib's GpsAvoid flag are excluded by default.
- A* uses a scaled straight-line lower-bound heuristic. The scale is reduced when any included edge length is shorter than its endpoint chord, preserving admissibility.
- The route command accepts manual ETS2 world X/Z start and destination coordinates, applies a maximum snap distance, and writes the selected Road sequence plus sampled TruckLib Road spline geometry to output/archive_navigation_route.json.
- Five routing unit tests pass in GitHub Actions. The Windows .NET 10 workflow builds the Probe and Routing projects with zero warnings and zero errors.

### Current command

```powershell
dotnet build .\src\dotnet\ETS2.Navigator.TruckLibProbe\ETS2.Navigator.TruckLibProbe.csproj -c Release
dotnet test .\tests\dotnet\ETS2.Navigator.Routing.Tests\ETS2.Navigator.Routing.Tests.csproj -c Release

.\src\dotnet\ETS2.Navigator.TruckLibProbe\bin\Release\net10.0-windows\ETS2.Navigator.TruckLibProbe.exe --route-archive-map "<ETS2 game directory>" <startX> <startZ> <destinationX> <destinationZ>
```

Coordinates are ETS2 world X/Z metres. The default node snap distance is 250 metres.

### Not implemented yet

- Interactive map-based selection of start and destination.
- Live truck position and heading from a verified telemetry provider.
- Company-yard entrance/exit connectors.
- Route progress, next-manoeuvre calculation and automatic rerouting.
- WPF route viewer and transparent in-game HUD.
- Full archive-priority handling for arbitrary mod archives or seasonal External Map Data.

### Immediate next implementation task

Build the interactive route-selection and visualization layer around the now-tested routing core:

1. Export a versioned navigation graph with a source manifest from the loaded vanilla map.
2. Add a map view that lets the user choose start and destination positions without hand-entering world coordinates.
3. Render the selected route from Road spline geometry and expose route distance and segment details.
4. After the map-only workflow is proven, add a version-checked telemetry provider and the transparent HUD.

Do not patch or rewrite the original map data to suppress unresolved-reference diagnostics. Those diagnostics remain useful for graph validation, but they are not a reason to modify game files.

## 14. Reference links

- [TruckLib repository](https://github.com/sk-zk/TruckLib)
- [TruckLib NuGet package](https://www.nuget.org/packages/TruckLib/)
- [TruckLib API documentation](https://sk-zk.github.io/trucklib/master/)
- [TruckLib Map.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Map.cs)
- [TruckLib Road.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Road.cs)
- [TruckLib PolylineItem.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/PolylineItem.cs)
- [TruckLib Node.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Node.cs)
- [TruckNav-Sim](https://github.com/Rares-Muntean/TruckNav-Sim)
- [TruckNav-Sim routing algorithm](https://github.com/Rares-Muntean/TruckNav-Sim/blob/master/app/assets/utils/routing/algorithm.ts)
- [TruckNav-Sim route execution](https://github.com/Rares-Muntean/TruckNav-Sim/blob/master/app/assets/utils/routing/routeExecution.ts)
- [truckermudgeon/maps](https://github.com/truckermudgeon/maps)
- [RenCloud/scs-sdk-plugin](https://github.com/RenCloud/scs-sdk-plugin)
- [SCS Telemetry SDK documentation](https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry)
- [WPF Window.AllowsTransparency](https://learn.microsoft.com/dotnet/api/system.windows.window.allowstransparency)
- [Windows system backdrops](https://learn.microsoft.com/windows/apps/develop/ui/system-backdrops)
