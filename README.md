# ETS2 MapLab / Navigator

A read-only ETS2 map research toolkit with an emerging shortest-distance navigation backend. The project reads local game data; it does not modify SCS archives or extracted map files.

## Road graph recovery

The zero-edge investigation and implementation gates are tracked here:

- [Road Graph Recovery Plan](docs/ROAD_GRAPH_RECOVERY_PLAN.md)
- [Road Graph Forensic Findings](docs/ROAD_GRAPH_FORENSIC_FINDINGS.md)

The current recovery branch adds lossless Road disposition accounting, exact-first definition-key resolution, and Python/.NET regression checks. Real archive validation still requires a focused sector-cluster run against the installed ETS2 data before the full-map scan.

## Current capabilities

- Python parser for ETS2 map headers, item records, Nodes and Road topology.
- .NET 10 map loading through TruckLib 0.5.4 from the installed game archives.
- Archive and sector diagnostics for the currently supported vanilla map sources.
- Directed road-graph compilation and A* shortest-distance routing.
- Route output with snapped endpoints, Road UIDs and sampled Road spline points in ETS2 world coordinates.
- PPD prefab AI navigation extraction, including directed curve transitions and physical prefab-node connector references.

## Current product boundary

The current route command is a development milestone, not yet a complete in-game mod. Start and destination coordinates are supplied manually. Directed PPD AI curves are merged into the road routing graph through their mapped physical prefab nodes. This enables route search through prefab interiors, subject to validation against the installed game map. Live truck telemetry, company-yard access matching, a WPF route viewer and the transparent in-game HUD are not implemented yet.

See:
- [Navigator architecture and delivery plan](docs/NAVIGATOR_ARCHITECTURE_PLAN.md)
- [Shortest-route MVP](docs/SHORTEST_ROUTE_MVP.md)
- [Binary format research](docs/FORMAT_RESEARCH.md)
- [Item serializer coverage](docs/ITEM_SERIALIZER_COVERAGE.md)

## Requirements

- Windows 10/11
- .NET 10 SDK
- Python 3.12+ for the Python research tools
- Git

## Python development setup

    py -3.12 -m venv .venv
    .\.venv\Scripts\Activate.ps1
    python -m pip install -e ".[dev]"

## Run the Python tools

    python -m ets2_maplab --help
    python -m ets2_maplab inspect <path-to-file>
    python -m ets2_maplab header <path-to-map-file>
    python -m ets2_maplab item-prefix <path-to-sector-base-aux-or-snd-file>
    python -m ets2_maplab cut-plane <path-to-sector-base-file>
    python -m ets2_maplab road-after-cut-plane <path-to-sector-base-file>
    python -m ets2_maplab base-analyze <path-to-sector-base-file>
    python -m ets2_maplab base-analyze <path-to-sector-base-file> --json
    python -m pytest

The base analyzer walks supported .base item records, reads the sector Node array and builds a directed Road inventory. Unknown or malformed item layouts stop parsing with an offset diagnostic. Road/Prefab .data payloads remain a separate parsing task.

## Build and test the .NET routing core

    dotnet build .\src\dotnet\ETS2.Navigator.TruckLibProbe\ETS2.Navigator.TruckLibProbe.csproj -c Release
    dotnet test .\tests\dotnet\ETS2.Navigator.Routing.Tests\ETS2.Navigator.Routing.Tests.csproj -c Release

## Calculate a shortest route

Coordinates are ETS2 world X/Z positions in metres. The default maximum snap distance is 250 metres.

    .\src\dotnet\ETS2.Navigator.TruckLibProbe\bin\Release\net10.0-windows\ETS2.Navigator.TruckLibProbe.exe --route-archive-map "C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2" <startX> <startZ> <destinationX> <destinationZ> [maximumSnapDistanceMeters]

The command writes:
- output/archive_map_probe.json
- output/archive_navigation_route.json
- output/prefab_navigation_graph.json (when prefab PPD data is available)

The route objective is minimum total distance, using Road lengths and PPD AI curve lengths. Roads marked GPS avoid are excluded by default. Road and prefab-curve directions are preserved; reverse edges are not fabricated.

## Data policy

Do not commit:
- ETS2 installation files or .scs archives;
- extracted proprietary game assets or map data;
- save games, profiles, credentials or personal paths;
- virtual environments, caches or generated binary outputs.

Use local folders under data/; only small synthetic fixtures and documentation may be committed.

## License

No license has been assigned yet. All rights remain reserved by the respective owners.


## Continuous integration

The Windows Navigator routing workflow builds the TruckLib probe and runs the routing unit tests for this feature branch and pull requests targeting main.
