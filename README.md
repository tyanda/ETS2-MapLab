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
python -m pytest
```

The `header` command reads only the common 16-byte map header. The `item-prefix` command reads the item count and common prefix of the first item in a `.base`, `.aux`, or `.snd` file. The `cut-plane` command decodes the node references in the first Cut Plane item in a `.base` file. The `road-after-cut-plane` command decodes the fixed routing fields of the Road immediately after that Cut Plane. No command currently decodes an entire sector or its node array.

## Data policy

Do not commit:

- ETS2 installation files or `.scs` archives;
- extracted proprietary game assets or map data;
- save games, profiles, credentials, or personal paths;
- virtual environments, caches, and generated binary outputs.

Use local folders under `data/`; only small synthetic fixtures and documentation may be committed.

## Project status

Research scaffold with defensive common-header and first-item-prefix readers, plus bounded Cut Plane and Road base-prefix decoders. Complete item arrays, sector node records, Road .data payloads, and full road connectivity remain under investigation. Binary formats and map semantics are not considered verified until supported by reproducible samples and tests.

## License

No license has been assigned yet. All rights remain reserved by the respective owners.
