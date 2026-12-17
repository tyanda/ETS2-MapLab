"""Strict ETS2 .base item walker, Node reader and directed Road graph builder."""

from __future__ import annotations

import json
import math
import struct
from collections import Counter
from dataclasses import asdict, dataclass
from pathlib import Path

from ets2_maplab.parser.header import MapFormatError, decode_token, parse_map_header
from ets2_maplab.parser.road import (
    ROAD_ITEM_SIZE,
    ROAD_LENGTH_OFFSET,
    ROAD_NODE_UIDS_OFFSET,
    ROAD_TYPE_TOKEN_OFFSET,
)

ITEM_TYPES = {
    0x01: "Terrain", 0x02: "Buildings", 0x03: "Road", 0x04: "Prefab",
    0x05: "Model", 0x06: "Company", 0x07: "Service", 0x08: "CutPlane",
    0x09: "Mover", 0x0B: "EnvironmentArea", 0x0C: "CityArea",
    0x0D: "Hinge", 0x0F: "AnimatedModel", 0x12: "MapOverlay",
    0x13: "Ferry", 0x15: "Sound", 0x16: "Garage", 0x17: "CameraPoint",
    0x1C: "Walker", 0x22: "Trigger", 0x23: "FuelPump", 0x24: "Sign",
    0x25: "BusStop", 0x26: "TrafficArea", 0x27: "BezierPatch",
    0x28: "Compound", 0x29: "Trajectory", 0x2A: "MapArea",
    0x2B: "FarModel", 0x2C: "Curve", 0x2D: "CameraPath",
    0x2E: "Cutscene", 0x2F: "Hookup", 0x30: "VisibilityArea", 0x31: "Gate",
}
NODE_SIZE = 56
MAX_COUNT = 1_000_000
MAX_STRING = 16 * 1024 * 1024


class UnsupportedItemTypeError(MapFormatError):
    """No boundary decoder is registered for this item type."""


class Reader:
    def __init__(self, data: bytes, pos: int = 0):
        self.data = memoryview(data)
        self.pos = pos
        self.size = len(data)

    @property
    def remaining(self) -> int:
        return self.size - self.pos

    def take(self, size: int, field: str = "field") -> memoryview:
        if size < 0 or self.pos + size > self.size:
            raise MapFormatError(
                f"truncated {field} at 0x{self.pos:X}: need {size}, "
                f"{self.remaining} bytes remain"
            )
        start = self.pos
        self.pos += size
        return self.data[start:self.pos]

    def unpack(self, fmt: str, field: str = "field"):
        return struct.unpack(fmt, self.take(struct.calcsize(fmt), field))

    def u8(self, field: str = "u8") -> int:
        return self.unpack("<B", field)[0]

    def u16(self, field: str = "u16") -> int:
        return self.unpack("<H", field)[0]

    def u32(self, field: str = "u32") -> int:
        return self.unpack("<I", field)[0]

    def u64(self, field: str = "u64") -> int:
        return self.unpack("<Q", field)[0]

    def count(self, field: str, width: int = 0, minimum: int = 0) -> int:
        n = self.u32(f"{field} count")
        if n > MAX_COUNT:
            raise MapFormatError(f"{field} count {n} exceeds safety limit {MAX_COUNT}")
        if width and n > self.remaining // width:
            raise MapFormatError(
                f"{field} count {n} cannot fit in {self.remaining} remaining bytes"
            )
        if n < minimum:
            raise MapFormatError(f"{field} count {n} is below minimum {minimum}")
        return n

    def tokens(self, field: str) -> None:
        self.take(self.count(field, 8) * 8, field)

    def refs(self, field: str, width: int = 8, minimum: int = 0) -> int:
        n = self.count(field, width, minimum)
        self.take(n * width, field)
        return n

    def floats(self, field: str) -> None:
        self.take(self.count(field, 4) * 4, field)

    def pascal(self, field: str) -> None:
        n = self.u64(f"{field} UTF-8 byte length")
        if n > MAX_STRING:
            raise MapFormatError(f"{field} length {n} exceeds safety limit {MAX_STRING}")
        self.take(n, field)


@dataclass(frozen=True, slots=True)
class ItemRecord:
    index: int
    type_id: int
    type_name: str
    uid: int
    offset: int
    end_offset: int
    road_type: str | None = None
    backward_node_uid: int | None = None
    forward_node_uid: int | None = None
    cached_length_meters: float | None = None

    @property
    def size(self) -> int:
        return self.end_offset - self.offset


@dataclass(frozen=True, slots=True)
class NodeRecord:
    uid: int
    x: float
    y: float
    z: float
    rotation_x: float
    rotation_y: float
    rotation_z: float
    rotation_w: float
    backward_item_uid: int
    forward_item_uid: int
    flags: int

    @property
    def position(self) -> tuple[float, float, float]:
        return self.x, self.y, self.z


@dataclass(frozen=True, slots=True)
class RoadEdge:
    road_uid: int
    road_type: str
    backward_node_uid: int
    forward_node_uid: int
    length_meters: float
    start_position: tuple[float, float, float] | None
    end_position: tuple[float, float, float] | None


@dataclass(frozen=True, slots=True)
class RoadGraph:
    edges: tuple[RoadEdge, ...]
    diagnostics: tuple[str, ...]


@dataclass(frozen=True, slots=True)
class BaseSection:
    game_id: str
    core_map_version: int
    game_map_version: int
    items: tuple[ItemRecord, ...]
    nodes: tuple[NodeRecord, ...]
    node_count_offset: int
    node_data_offset: int
    vis_area_child_count_offset: int
    vis_area_child_data_offset: int
    vis_area_child_uids: tuple[int, ...]
    file_size: int

    @property
    def item_counts(self) -> dict[int, int]:
        return dict(sorted(Counter(item.type_id for item in self.items).items()))

    @property
    def item_type_counts(self) -> dict[str, int]:
        counts = self.item_counts
        return {name: counts.get(type_id, 0) for type_id, name in sorted(ITEM_TYPES.items())}

    def road_graph(self) -> RoadGraph:
        return build_road_graph(self)

    def to_dict(self) -> dict[str, object]:
        graph = self.road_graph()
        return {
            "file_size": self.file_size,
            "game_id": self.game_id,
            "core_map_version": self.core_map_version,
            "game_map_version": self.game_map_version,
            "item_count": len(self.items),
            "item_type_counts": [
                {"type_id": tid, "type_hex": f"0x{tid:02X}", "type_name": name,
                 "count": self.item_counts.get(tid, 0)}
                for tid, name in sorted(ITEM_TYPES.items())
            ],
            "items": [asdict(item) for item in self.items],
            "node_count": len(self.nodes),
            "nodes": [asdict(node) for node in self.nodes],
            "node_count_offset": self.node_count_offset,
            "node_data_offset": self.node_data_offset,
            "vis_area_child_count": len(self.vis_area_child_uids),
            "vis_area_child_count_offset": self.vis_area_child_count_offset,
            "vis_area_child_data_offset": self.vis_area_child_data_offset,
            "road_graph": {
                "edge_count": len(graph.edges),
                "edges": [asdict(edge) for edge in graph.edges],
                "diagnostics": list(graph.diagnostics),
            },
        }


def _common(r: Reader) -> None:
    # _skip_item has already consumed the 8-byte item UID.
    # Skip only ten k-DOP floats, four flag bytes and view-distance byte.
    r.take(40 + 4 + 1, "common k-DOP suffix")


def _spheres(r: Reader) -> None:
    r.take(r.count("vegetation spheres", 20) * 20, "vegetation spheres")


def _terrain_quad(r: Reader) -> None:
    r.take(r.u16("terrain material count") * 10, "terrain materials")
    r.take(r.u16("terrain color count") * 4, "terrain colors")
    r.take(4, "terrain rows and columns")
    r.take(r.count("terrain quads", 4) * 4, "terrain quads")
    for field in ("terrain vertex offsets", "terrain normals"):
        r.take(r.count(field, 16) * 16, field)


def _action(r: Reader, named: bool) -> None:
    if named:
        r.take(8, "action name token")
    n = r.u32("action numeric parameter count")
    if n == 0xFFFFFFFF:
        return
    if n > MAX_COUNT or n > r.remaining // 4:
        raise MapFormatError(f"invalid action numeric parameter count {n}")
    r.take(n * 4, "action numeric parameters")
    for _ in range(r.count("action string parameters")):
        r.pascal("action string parameter")
    r.take(r.count("action target tags", 8) * 8, "action target tags")
    r.take(8, "action range and flags")


def _sign_board_override(r: Reader) -> None:
    r.take(8, "sign board area token")
    flags = r.u8("sign board flags")
    if flags == 0 or flags > 3:
        raise MapFormatError(
            f"invalid sign board override flags 0x{flags:02X} at 0x{r.pos - 1:X}"
        )
    if flags & 1:
        r.take(2, "sign board offset")
    if flags & 2:
        r.take(8, "sign board token")


def _sign_override(r: Reader) -> None:
    r.take(4 + 8, "sign override ID and area token")
    for _ in range(r.count("sign override attributes")):
        attr = r.u16("sign attribute type")
        r.take(4, "sign attribute index")
        widths = {1: 1, 2: 4, 3: 4, 4: 4, 6: 8}
        if attr == 5:
            r.pascal("sign string attribute")
        elif attr in widths:
            r.take(widths[attr], "sign attribute value")
        else:
            raise MapFormatError(f"unknown sign attribute type {attr} at 0x{r.pos - 6:X}")


def _subcurve(r: Reader) -> None:
    r.take(8 + 20 + 8 + 8 + 8 * 4, "subcurve fixed tokens and parameters")
    r.floats("subcurve height offsets")
    r.take(20, "subcurve offset parameters")


def _skip_item(r: Reader, type_id: int, depth: int = 0):
    name = ITEM_TYPES.get(type_id)
    if name is None:
        raise UnsupportedItemTypeError(
            f"unknown item type ID {type_id} (0x{type_id:08X}) at 0x{r.pos - 4:X}; "
            "stopped without guessing the record size"
        )
    if depth > 16:
        raise MapFormatError("nested Compound depth exceeds 16")
    if r.remaining < 8:
        raise MapFormatError(f"item {name} has no complete UID at 0x{r.pos:X}")
    uid = r.u64(f"{name} UID")
    road_type = back = forward = length = None

    if type_id == 3:
        start = r.pos - 12
        if start + ROAD_ITEM_SIZE > r.size:
            raise MapFormatError(
                f"truncated Road record at 0x{start:X}; needs {ROAD_ITEM_SIZE} bytes"
            )
        road_type_raw = struct.unpack_from(
            "<Q", r.data, start + ROAD_TYPE_TOKEN_OFFSET
        )[0]
        road_type = decode_token(road_type_raw)
        back, forward = struct.unpack_from("<2Q", r.data, start + ROAD_NODE_UIDS_OFFSET)
        length = struct.unpack_from("<f", r.data, start + ROAD_LENGTH_OFFSET)[0]
        if not math.isfinite(length):
            raise MapFormatError(
                f"Road cached length is not finite at 0x{start + ROAD_LENGTH_OFFSET:X}"
            )
        r.take(ROAD_ITEM_SIZE - 12, "Road record remainder")
        return uid, road_type, back, forward, length

    if type_id == 1:  # Terrain
        _common(r)
        r.take(16 + 24 + 12 + 30, "Terrain fixed fields and railings")
        for _ in range(2):
            r.take(26, "Terrain side profile")
            r.take(3 * 16, "Terrain road vegetation")
            r.take(4, "Terrain no-detail vegetation range")
        _spheres(r)
        _terrain_quad(r)
        _terrain_quad(r)
        r.take(32, "Terrain edge tokens")
    elif type_id == 2:  # Buildings
        _common(r)
        r.take(44, "Buildings fixed fields")
        r.floats("Buildings height offsets")
    elif type_id == 4:  # Prefab
        _common(r)
        r.take(16, "Prefab model and variant")
        r.tokens("Prefab additional parts")
        n = r.refs("Prefab nodes")
        r.refs("Prefab slave items")
        r.take(10 + n * 12 + 8, "Prefab ferry, origin, profiles and semaphore")
    elif type_id == 5:  # Model
        _common(r)
        r.take(24, "Model tokens")
        r.tokens("Model additional parts")
        r.take(36, "Model node, scale and terrain fields")
    elif type_id == 6:  # Company
        _common(r)
        r.take(32, "Company fixed fields")
        n = r.refs("Company spawn nodes")
        r.take(n * 4, "Company spawn flags")
    elif type_id == 7:  # Service
        _common(r)
        r.take(16, "Service node and prefab")
        r.refs("Service nodes")
    elif type_id == 8:  # Cut Plane
        _common(r)
        r.refs("Cut Plane nodes")
    elif type_id == 9:  # Mover
        _common(r)
        r.tokens("Mover tags")
        r.take(40, "Mover model and movement fields")
        r.floats("Mover cached lengths")
        r.refs("Mover nodes")
    elif type_id == 0x0B:  # EnvironmentArea
        _common(r)
        r.take(36, "EnvironmentArea fields")
    elif type_id == 0x0C:  # CityArea
        _common(r)
        r.take(24, "CityArea fields")
    elif type_id == 0x0D:  # Hinge
        _common(r)
        r.take(32, "Hinge fields")
    elif type_id == 0x0F:  # AnimatedModel
        _common(r)
        r.tokens("AnimatedModel tags")
        r.take(16, "AnimatedModel model and node")
    elif type_id == 0x12:  # MapOverlay
        _common(r)
        r.take(16, "MapOverlay look and node")
    elif type_id == 0x13:  # Ferry
        _common(r)
        r.take(36, "Ferry fields")
    elif type_id == 0x15:  # Sound
        _common(r)
        r.take(32, "Sound fields")
    elif type_id == 0x16:  # Garage
        _common(r)
        r.take(28, "Garage fixed fields")
        r.refs("Garage trailer spawn points")
    elif type_id == 0x17:  # CameraPoint
        _common(r)
        r.tokens("CameraPoint tags")
        r.take(8, "CameraPoint node")
    elif type_id == 0x1C:  # Walker
        _common(r)
        r.take(28, "Walker fixed fields")
        r.floats("Walker cached lengths")
        r.refs("Walker nodes")
    elif type_id == 0x22:  # Trigger
        _common(r)
        r.tokens("Trigger tags")
        n = r.refs("Trigger nodes")
        for _ in range(r.count("Trigger actions")):
            _action(r, True)
        if n == 1:
            r.take(4, "Trigger range")
    elif type_id == 0x23:  # FuelPump
        _common(r)
        r.take(16, "FuelPump node and prefab")
        r.refs("FuelPump nodes")
    elif type_id == 0x24:  # Sign
        _common(r)
        r.take(32, "Sign model, node, look and variant")
        n = r.u8("Sign board count")
        r.take(n * 24, "Sign board tokens")
        start = r.pos
        r.pascal("Sign template")
        if struct.unpack_from("<Q", r.data, start)[0]:
            for _ in range(r.count("Sign board overrides")):
                _sign_board_override(r)
            for _ in range(r.count("Sign object overrides")):
                _sign_override(r)
    elif type_id == 0x25:  # BusStop
        _common(r)
        r.take(24, "BusStop fields")
    elif type_id == 0x26:  # TrafficArea
        _common(r)
        r.tokens("TrafficArea tags")
        r.refs("TrafficArea nodes")
        r.take(12, "TrafficArea rule and range")
    elif type_id == 0x27:  # BezierPatch
        _common(r)
        r.take(16 * 12 + 4 + 8 + 4 + 3 * 11, "BezierPatch control points and vegetation")
        _spheres(r)
        _terrain_quad(r)
    elif type_id == 0x28:  # Compound
        _common(r)
        r.take(8, "Compound node")
        for _ in range(r.count("Compound nested items")):
            nested_type = r.u32("Compound nested item type")
            _skip_item(r, nested_type, depth + 1)
        n = r.count("Compound nested nodes", NODE_SIZE)
        r.take(n * NODE_SIZE, "Compound nested nodes")
    elif type_id == 0x29:  # Trajectory
        _common(r)
        r.refs("Trajectory nodes")
        r.take(8, "Trajectory access rule")
        for _ in range(r.count("Trajectory rules")):
            r.take(12, "Trajectory rule index and token")
            r.floats("Trajectory rule parameters")
        n = r.count("Trajectory checkpoints", 16)
        r.take(n * 16, "Trajectory checkpoints")
        r.tokens("Trajectory tags")
    elif type_id == 0x2A:  # MapArea
        _common(r)
        r.refs("MapArea nodes")
        r.take(4, "MapArea color")
    elif type_id == 0x2B:  # FarModel
        _common(r)
        r.take(8, "FarModel dimensions")
        n = r.count("FarModel models", 20)
        r.take(n * 20, "FarModel models")
        n = r.count("FarModel children", 8)
        r.take(n * 8, "FarModel children")
        n = r.count("FarModel nodes", 8, 1)
        r.take(n * 8, "FarModel nodes")
    elif type_id == 0x2C:  # Curve
        _common(r)
        r.take(40, "Curve nodes, length and subcurve mask")
        mask = struct.unpack_from("<I", r.data, r.pos - 4)[0]
        if mask.bit_count() > r.remaining // 8:
            raise MapFormatError(f"Curve mask requires {mask.bit_count()} subcurves")
        for _ in range(mask.bit_count()):
            _subcurve(r)
    elif type_id == 0x2D:  # CameraPath
        _common(r)
        r.tokens("CameraPath tags")
        r.refs("CameraPath path nodes")
        r.refs("CameraPath track points")
        r.refs("CameraPath control nodes")
        n = r.count("CameraPath keyframes", 40)
        r.take(n * 40 + 4, "CameraPath keyframes and speed")
    elif type_id == 0x2E:  # Cutscene
        _common(r)
        r.tokens("Cutscene tags")
        r.take(8, "Cutscene node")
        for _ in range(r.count("Cutscene actions")):
            _action(r, False)
    elif type_id == 0x2F:  # Hookup
        _common(r)
        r.pascal("Hookup name")
        r.take(8, "Hookup node")
    elif type_id == 0x30:  # VisibilityArea
        _common(r)
        r.take(16, "VisibilityArea node and dimensions")
        r.refs("VisibilityArea children")
    elif type_id == 0x31:  # Gate
        _common(r)
        r.take(8, "Gate model")
        r.refs("Gate nodes", minimum=1)
        for _ in range(2):
            r.pascal("Gate activation trigger")
            r.take(4, "Gate activation node index")
    else:
        raise UnsupportedItemTypeError(f"known item {name} has no walker")
    return uid, road_type, back, forward, length


def parse_base_section(data: bytes) -> BaseSection:
    if len(data) < 20:
        raise MapFormatError(f"base section needs at least 20 bytes; got {len(data)}")
    header = parse_map_header(data)
    if header.game_id != "euro2":
        raise MapFormatError(f"expected euro2 map data, found {header.game_id!r}")
    r = Reader(data, 16)
    item_count = r.u32("base item count")
    if item_count > MAX_COUNT:
        raise MapFormatError(f"base item count {item_count} exceeds safety limit")
    items: list[ItemRecord] = []
    for index in range(item_count):
        offset = r.pos
        type_id = r.u32(f"item[{index}] type ID")
        name = ITEM_TYPES.get(type_id)
        if name is None:
            raise UnsupportedItemTypeError(
                f"unknown item type ID {type_id} (0x{type_id:08X}) at "
                f"0x{offset:X}; item index {index}/{item_count}; "
                "stopped without guessing the record size"
            )
        try:
            values = _skip_item(r, type_id)
        except UnsupportedItemTypeError as exc:
            raise UnsupportedItemTypeError(
                f"item[{index}] {name} (0x{type_id:02X}) at 0x{offset:X}: {exc}"
            ) from exc
        except MapFormatError as exc:
            raise MapFormatError(
                f"item[{index}] {name} (0x{type_id:02X}) at 0x{offset:X}: {exc}"
            ) from exc
        uid, road_type, backward, forward, length = values
        items.append(ItemRecord(
            index, type_id, name, uid, offset, r.pos,
            road_type, backward, forward, length
        ))

    node_count_offset = r.pos
    node_count = r.count("sector nodes", NODE_SIZE)
    node_data_offset = r.pos
    nodes: list[NodeRecord] = []
    seen_nodes: set[int] = set()
    for index in range(node_count):
        offset = r.pos
        uid, px, py, pz, qw, qx, qy, qz, backward, forward, flags = r.unpack(
            "<Q3i4f2QI", f"node[{index}]"
        )
        if not all(math.isfinite(v) for v in (qw, qx, qy, qz)):
            raise MapFormatError(f"node[{index}] non-finite WXYZ quaternion at 0x{offset:X}")
        if uid in seen_nodes:
            raise MapFormatError(f"duplicate node UID 0x{uid:016X} at 0x{offset:X}")
        seen_nodes.add(uid)
        nodes.append(NodeRecord(
            uid, px / 256.0, py / 256.0, pz / 256.0,
            qx, qy, qz, qw, backward, forward, flags
        ))

    vis_area_child_count_offset = r.pos
    n = r.count("visibility-area child UIDs", 8)
    vis_area_child_data_offset = r.pos
    children = tuple(r.u64("visibility-area child UID") for _ in range(n))
    if r.pos != r.size:
        raise MapFormatError(
            f"unexpected trailing bytes at 0x{r.pos:X}: {r.remaining} byte(s); "
            f"node count field was at 0x{node_count_offset:X}"
        )
    uids = [item.uid for item in items]
    duplicates = sorted(uid for uid, count in Counter(uids).items() if count > 1)
    if duplicates:
        raise MapFormatError(
            "duplicate item UID(s): " + ", ".join(f"0x{uid:016X}" for uid in duplicates[:8])
        )
    return BaseSection(
        game_id=header.game_id,
        core_map_version=header.core_map_version,
        game_map_version=header.game_map_version,
        items=tuple(items),
        nodes=tuple(nodes),
        node_count_offset=node_count_offset,
        node_data_offset=node_data_offset,
        vis_area_child_count_offset=vis_area_child_count_offset,
        vis_area_child_data_offset=vis_area_child_data_offset,
        vis_area_child_uids=children,
        file_size=len(data),
    )


def read_base_section(path: Path) -> BaseSection:
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")
    try:
        return parse_base_section(path.read_bytes())
    except MapFormatError as exc:
        raise MapFormatError(f"{path}: {exc}") from exc


def build_road_graph(section: BaseSection) -> RoadGraph:
    nodes = {node.uid: node for node in section.nodes}
    edges: list[RoadEdge] = []
    diagnostics: list[str] = []
    for item in section.items:
        if item.type_id != 3:
            continue
        assert item.backward_node_uid is not None
        assert item.forward_node_uid is not None
        assert item.cached_length_meters is not None
        start = nodes.get(item.backward_node_uid)
        end = nodes.get(item.forward_node_uid)
        if start is None:
            diagnostics.append(
                f"Road 0x{item.uid:016X}: missing backward Node "
                f"0x{item.backward_node_uid:016X}"
            )
        if end is None:
            diagnostics.append(
                f"Road 0x{item.uid:016X}: missing forward Node "
                f"0x{item.forward_node_uid:016X}"
            )
        if start is not None and start.forward_item_uid != item.uid:
            diagnostics.append(
                f"Road 0x{item.uid:016X}: backward Node 0x{start.uid:016X} "
                "does not link to this Road through forward_item_uid"
            )
        if end is not None and end.backward_item_uid != item.uid:
            diagnostics.append(
                f"Road 0x{item.uid:016X}: forward Node 0x{end.uid:016X} "
                "does not link to this Road through backward_item_uid"
            )
        edges.append(RoadEdge(
            item.uid, item.road_type or "", item.backward_node_uid,
            item.forward_node_uid, item.cached_length_meters,
            None if start is None else start.position,
            None if end is None else end.position,
        ))
    return RoadGraph(tuple(edges), tuple(diagnostics))


def format_base_inventory(section: BaseSection) -> str:
    graph = section.road_graph()
    lines = [
        f"Game: {section.game_id} | map versions: {section.core_map_version}/"
        f"{section.game_map_version}",
        f"Items: {len(section.items)} | Nodes: {len(section.nodes)} | "
        f"Visibility-area children: {len(section.vis_area_child_uids)}",
        f"Node count field: 0x{section.node_count_offset:X} | "
        f"Node records: 0x{section.node_data_offset:X}",
        f"Visibility child count: 0x{section.vis_area_child_count_offset:X} | "
        f"Child UIDs: 0x{section.vis_area_child_data_offset:X}",
        "",
        "Item type inventory:",
        "ID    Type                  Count",
        "----- --------------------- -----",
    ]
    for type_id, name in sorted(ITEM_TYPES.items()):
        lines.append(
            f"0x{type_id:02X}  {name:21} "
            f"{section.item_counts.get(type_id, 0):5d}"
        )
    lines.extend([
        "",
        "Item boundaries:",
        "Idx  Type             Start      End        Size  UID",
        "---- ---------------- ---------- ---------- ----- ----------------",
    ])
    for item in section.items:
        lines.append(
            f"{item.index:4d}  {item.type_name:16} "
            f"0x{item.offset:08X} 0x{item.end_offset:08X} "
            f"{item.size:5d} 0x{item.uid:016X}"
        )
    lines.extend(["", f"Road graph: {len(graph.edges)} directed edge(s)"])
    for edge in graph.edges:
        lines.append(
            f"Road 0x{edge.road_uid:016X} [{edge.road_type}] "
            f"0x{edge.backward_node_uid:016X} -> 0x{edge.forward_node_uid:016X} "
            f"{edge.length_meters:.3f} m"
        )
    lines.append(f"Graph diagnostics: {len(graph.diagnostics)}")
    lines.extend(f"- {message}" for message in graph.diagnostics)
    lines.append(f"Validated EOF: 0x{section.file_size:X}")
    return "\n".join(lines)


def format_base_json(section: BaseSection) -> str:
    graph = section.road_graph()
    value = section.to_dict()
    value["road_graph"] = {
        "edge_count": len(graph.edges),
        "edges": [asdict(edge) for edge in graph.edges],
        "diagnostics": list(graph.diagnostics),
    }
    return json.dumps(value, indent=2, ensure_ascii=False)
