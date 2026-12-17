# Shortest-route MVP

## Purpose

This phase adds the first usable routing backend to the existing TruckLib map reader. It computes a shortest-distance route (not fastest-time) between two ETS2 world positions.

## Command

Run from the repository root after building the Probe project:

    dotnet build .\src\dotnet\ETS2.Navigator.TruckLibProbe\ETS2.Navigator.TruckLibProbe.csproj -c Release

    .\src\dotnet\ETS2.Navigator.TruckLibProbe\bin\Release\net10.0-windows\ETS2.Navigator.TruckLibProbe.exe --route-archive-map "C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2" <startX> <startZ> <destinationX> <destinationZ> [maximumSnapDistanceMeters]

Coordinates are ETS2 world X/Z coordinates in metres. The default node snap limit is 250 metres. The route report is written to output\archive_navigation_route.json.

## Current routing rules

- Road items become directed edges from Road.Node to Road.ForwardNode.
- Edge weight is the Road cached length in metres.
- Roads flagged GpsAvoid are excluded by default.
- Missing endpoints, invalid/non-positive lengths, duplicate IDs and self-loops are reported and not inserted.
- A* uses a straight-line lower-bound heuristic. Its scale is reduced from source edge lengths when needed to preserve admissibility.
- Start and destination coordinates are snapped to the nearest usable directed graph nodes, with a configurable maximum snap distance.
- The report includes the snapped nodes, distance, road IDs and sampled Road spline geometry in ETS2 world coordinates.

## Important limits

This is a routing-core milestone, not yet an in-game mod/HUD:

- Start and destination positions are supplied manually on the command line.
- Company-yard access connectors and live truck-position telemetry are not implemented.
- The graph preserves Road item direction; reverse edges are never invented.
- Road geometry in the output is sampled from TruckLib's Road spline, but display projection and an in-game overlay are separate tasks.
- GpsAvoid handling is based on TruckLib's property meaning; route quality still needs validation against real game journeys.
- The map reader currently uses the six archive sources discovered by the existing Probe logic. This is not a general implementation of every mod archive priority or seasonal External Map Data.

## Tests

    dotnet test .\tests\dotnet\ETS2.Navigator.Routing.Tests\ETS2.Navigator.Routing.Tests.csproj -c Release

The tests cover directedness, minimum-distance selection, GPS-avoid filtering, snap limits and invalid road lengths.
