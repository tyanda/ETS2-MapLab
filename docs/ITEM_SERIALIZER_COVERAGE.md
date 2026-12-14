# Item serializer coverage

## Scope and evidence

This registry is based on the item-type enum, serializer factory and per-type
Deserialize implementations in the open-source
[TruckLib project](https://github.com/sk-zk/TruckLib). The parser follows the
serializer field order to calculate record boundaries. It does not attempt to
recreate every editor property or renderable asset.

TruckLib and the community map-format notes are reverse-engineered references,
not an official SCS binary-format specification. A type being registered means
that a bounded skip rule exists in MapLab; it does not mean every game version,
edge case or item payload has been independently validated against local game
files. The local sector analysis and exact end-of-file check are the acceptance
tests for each new sample.

The .data stream is separate. This walker does not consume .data payloads
when determining .base item boundaries.

## Known item IDs

All 35 IDs exposed by the referenced TruckLib serializer factory are listed,
including types that may have a zero count in a particular sector.

| ID | Type | Boundary fields handled by the walker |
|---:|---|---|
| 0x01 | Terrain | Endpoint nodes, offsets, length/seed, railings, two side profiles, vegetation, vegetation spheres, two terrain-quad blocks and edge tokens. |
| 0x02 | Buildings | Common k-DOP data, fixed building fields and counted height floats. |
| 0x03 | Road | Fixed 269-byte record; road type token, backward/forward Node UIDs and cached length are exposed. |
| 0x04 | Prefab | Model/variant tokens, additional parts, node and slave-item references, node profiles and semaphore token. |
| 0x05 | Model | Model/look/variant tokens, additional part tokens and node/scale/terrain fields. |
| 0x06 | Company | Fixed company fields, counted spawn-node references and per-spawn flags. |
| 0x07 | Service | Node and prefab references plus a counted node-reference list. |
| 0x08 | CutPlane | Counted Node UID list. |
| 0x09 | Mover | Tags, fixed movement fields, counted cached lengths and Node UID list. |
| 0x0B | EnvironmentArea | Fixed environment-area payload. |
| 0x0C | CityArea | Fixed city-area payload. |
| 0x0D | Hinge | Fixed model/look/node/rotation payload. |
| 0x0F | AnimatedModel | Counted tags and fixed model/node fields. |
| 0x12 | MapOverlay | Fixed look and Node reference fields. |
| 0x13 | Ferry | Fixed port, prefab, node and unload-offset fields. |
| 0x15 | Sound | Fixed sound token, dimensions and Node fields. |
| 0x16 | Garage | Fixed fields and counted trailer-spawn Node references. |
| 0x17 | CameraPoint | Counted tags and Node reference. |
| 0x1C | Walker | Fixed fields, counted cached lengths and Node list. |
| 0x22 | Trigger | Tags, Node list, action list and conditional range field. |
| 0x23 | FuelPump | Fixed node/prefab references and counted Node list. |
| 0x24 | Sign | Model/node/look/variant, counted sign boards, length-prefixed template and conditional override lists. |
| 0x25 | BusStop | Fixed bus-stop payload. |
| 0x26 | TrafficArea | Counted tags, Node list and fixed rule/range fields. |
| 0x27 | BezierPatch | 4×4 control-point vectors, tessellation, Node, seed, fixed vegetation entries, vegetation spheres and terrain-quad data. |
| 0x28 | Compound | Recursive nested item records followed by a counted local Node array. |
| 0x29 | Trajectory | Common k-DOP prefix, Node list, access rule, counted rules and parameters, checkpoints and tags. |
| 0x2A | MapArea | Counted polygon Node list and color. |
| 0x2B | FarModel | Counted model entries, child item references and Node references. |
| 0x2C | Curve | Fixed node/length/mask block and one variable Subcurve record per set mask bit. |
| 0x2D | CameraPath | Tags, path/track/control Node lists, counted keyframes and speed. |
| 0x2E | Cutscene | Tags, Node reference and counted actions. |
| 0x2F | Hookup | UTF-8 length-prefixed name and Node reference. |
| 0x30 | VisibilityArea | Node/dimensions and counted child item references. |
| 0x31 | Gate | Model token, Node list and two fixed-capacity activation trigger/index slots. |

## Shared decoding rules

- Every top-level item begins with a 32-bit type ID. The common k-DOP prefix
  then contains a 64-bit UID, ten 32-bit floats, 32-bit flags and an 8-bit view
  distance. The total common prefix is 57 bytes including the type ID.
- Road is treated as a fixed 269-byte top-level record. .data payloads are
  not used to calculate that boundary.
- Variable list counts are read as unsigned 32-bit integers and checked against
  both a safety ceiling and the remaining buffer before advancing.
- SCS strings read by the reference implementation use an unsigned 64-bit
  UTF-8 byte length followed by that many bytes.
- Compound recursively contains typed items. Recursion depth is limited.
- The item array is followed by a 32-bit Node count, fixed 56-byte Node records,
  and a 32-bit visibility-area child count followed by 64-bit item UIDs.
- Node position components are signed 32-bit fixed-point values divided by
  256. The on-disk quaternion order is WXYZ. The remaining fields are backward
  item UID, forward item UID and flags.

## Safety and diagnostics

The walker must stop on:
- an unknown item type ID;
- a known type without a boundary rule;
- a truncated fixed field or counted array;
- a count above the parser safety limit;
- an invalid nested Compound depth;
- a duplicate item or Node UID;
- unexpected bytes after the visibility-area child list.

Errors include the item index and byte offset where available. The walker does
not scan forward for a plausible next type ID and never guesses a record size.

## Road graph

For each Road, MapLab creates a directed edge from its backward Node UID to
its forward Node UID, preserving the cached length and road type. Node links
are checked against the Road item UID and unresolved endpoints are reported
as graph diagnostics. A graph is not considered clean merely because edge
records were created; link diagnostics must also be reviewed.

## Implementation status

src/ets2_maplab/parser/base.py contains the registered boundaries, Node
reader, inventory model and Road graph builder. The CLI command is
python -m ets2_maplab base-analyze <path-to-sector-base-file>; --json
writes the detailed result.

The type frequencies are calculated from each actual input file at runtime.
The text report includes every item index, type, start/end offset, byte size
and UID. It also reports the Node-count field offset, Node-record start offset,
visibility-child count offset and child-list start offset. The JSON report
contains the same offsets in structured form.

The frequencies are deliberately not copied into this document because no
current frequency table has yet been confirmed against the user's local sector
by the new full walker. Run the command on the target sector and verify:
1. all declared item records are consumed;
2. the following Node count and 56-byte records fit;
3. the visibility child list ends exactly at EOF;
4. every Road endpoint resolves to a Node;
5. the Node backward/forward item links agree with the corresponding Road
   references, or are recorded as diagnostics.
