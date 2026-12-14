# ETS2 MapLab

Research and development toolkit for inspecting Euro Truck Simulator 2 map data and building tools for custom map development.

> This project starts as a read-only research tool. It does not modify game archives or proprietary game data.

## Goals

- Inspect extracted ETS2 map files and report binary metadata.
- Build a documented, testable parser as formats become verified.
- Model sectors and map entities.
- Explore road connectivity and graph representations.
- Visualize extracted map data.
- Keep game data, archives, and local environments out of version control.

## Architecture plan

The next product direction is a native .NET 10 navigation application using TruckLib for map loading, a project-owned graph compiler and routing engine, a version-checked telemetry adapter, and separate WPF main-window/HUD surfaces.

See [ETS2 Navigator — Architecture & Delivery Plan](docs/NAVIGATOR_ARCHITECTURE_PLAN.md) for the architecture, scope, implementation phases, acceptance criteria, risk register, licensing notes and first implementation task.

## Requirements

- Windows 10/11
- Python 3.12+
- Git
- Visual Studio Code

## Development setup

```powershell
py -3.12 -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install -e ".[dev]"
```

Select `.venv\Scripts\python.exe` as the VS Code interpreter.

## Run

```powershell
python -m ets2_maplab --help
python -m ets2_maplab inspect <path-to-file>
python -m ets2_maplab header <path-to-map-file>
python -m ets2_maplab item-prefix <path-to-sector-base-aux-or-snd-file>
python -m ets2_maplab cut-plane <path-to-sector-base-file>
python -m ets2_maplab road-after-cut-plane <path-to-sector-base-file>
python -m ets2_maplab base-analyze <path-to-sector-base-file>
python -m ets2_maplab base-analyze <path-to-sector-base-file> --json
python -m pytest
```

The `base-analyze` command walks the item records in a `.base` file, reads the sector Node array, reports the count of each known item type, checks record boundaries and builds a directed Road graph. Unknown or malformed item layouts stop parsing with an offset diagnostic. Add `--json` for machine-readable output. The .data payload remains a separate parsing task. See [item serializer coverage](docs/ITEM_SERIALIZER_COVERAGE.md) for the known type registry and layout notes.

## Data policy

Do not commit:

- ETS2 installation files or `.scs` archives;
- extracted proprietary game assets or map data;
- save games, profiles, credentials, or personal paths;
- virtual environments, caches, and generated binary outputs.

Use local folders under `data/`; only small synthetic fixtures and documentation may be committed.

## Project status

Read-only parser with common-header, item-prefix, Cut Plane and Road readers, plus a strict .base item walker, Node reader, per-type inventory and directed Road graph builder. The walker has bounded handlers for the 35 known item IDs in the referenced TruckLib serializer registry. Its boundaries still require validation against each local game build; unknown IDs stop parsing instead of being skipped speculatively. Road/Prefab .data payloads remain separate.

## License

No license has been assigned yet. All rights remain reserved by the respective owners.
