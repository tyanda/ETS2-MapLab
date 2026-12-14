"""Bounded decoder for the fixed base payload of an ETS2 Road item.

The field order and widths are cross-checked against the community map-format
notes and TruckLib's RoadSerializer. The variable data payload is not read.
"""

from __future__ import annotations

import math
import struct
from dataclasses import dataclass
from pathlib import Path

from ets2_maplab.parser.cut_plane import read_first_cut_plane
from ets2_maplab.parser.header import MapFormatError, decode_token, parse_map_header
from ets2_maplab.parser.items import COMMON_ITEM_PREFIX_SIZE, ItemPrefix

ROAD_ITEM_TYPE_ID = 3

# RoadSerializer's fixed base payload after the common k-DOP item prefix:
# four road-flag bytes, 14 tokens, two profile floats, six railing
# (token + int16) pairs, two int32 height offsets, two node UIDs, one float.
ROAD_FLAGS_SIZE = 4
ROAD_TOKEN_COUNT_BEFORE_NODES = 14
ROAD_PROFILE_COEFFICIENTS_SIZE = 2 * 4
ROAD_RAILING_ENTRY_COUNT = 6
ROAD_RAILING_ENTRY_SIZE = 8 + 2
ROAD_HEIGHT_OFFSETS_SIZE = 2 * 4
ROAD_NODE_UIDS_SIZE = 2 * 8
ROAD_LENGTH_SIZE = 4

ROAD_TYPE_TOKEN_OFFSET = COMMON_ITEM_PREFIX_SIZE + ROAD_FLAGS_SIZE
ROAD_NODE_UIDS_OFFSET = (
    COMMON_ITEM_PREFIX_SIZE
    + ROAD_FLAGS_SIZE
    + ROAD_TOKEN_COUNT_BEFORE_NODES * 8
    + ROAD_PROFILE_COEFFICIENTS_SIZE
    + ROAD_RAILING_ENTRY_COUNT * ROAD_RAILING_ENTRY_SIZE
    + ROAD_HEIGHT_OFFSETS_SIZE
)
ROAD_LENGTH_OFFSET = ROAD_NODE_UIDS_OFFSET + ROAD_NODE_UIDS_SIZE
ROAD_ITEM_SIZE = ROAD_LENGTH_OFFSET + ROAD_LENGTH_SIZE


@dataclass(frozen=True, slots=True)
class RoadItemPrefix:
    """Routing-relevant fields from one Road item's fixed base payload."""

    prefix: ItemPrefix
    road_flags: tuple[int, int, int, int]
    road_type_raw: int
    road_type: str
    backward_node_uid: int
    forward_node_uid: int
    cached_length_meters: float
    item_offset: int
    next_item_offset: int
    next_item_type_id: int | None


def parse_road_item_prefix(
    data: bytes, *, file_size: int | None = None, item_offset: int = 0
) -> RoadItemPrefix:
    """Parse the fixed base payload of one Road item.

    The buffer must start at the item's type ID and contain its 269-byte fixed
    record. Four additional bytes are optional and used to report the next
    item's type ID. item_offset is the item's absolute file offset.
    """
    if item_offset < 0:
        raise ValueError("item_offset must be zero or greater")
    if len(data) < ROAD_ITEM_SIZE:
        raise MapFormatError(
            f"Road item requires {ROAD_ITEM_SIZE} bytes; received {len(data)}"
        )

    actual_file_size = item_offset + len(data) if file_size is None else file_size
    if item_offset + ROAD_ITEM_SIZE > actual_file_size:
        raise MapFormatError(
            f"Road item at offset {item_offset} extends past file size "
            f"{actual_file_size}"
        )

    item_type_id = struct.unpack_from("<I", data, 0)[0]
    if item_type_id != ROAD_ITEM_TYPE_ID:
        raise MapFormatError(
            f"expected Road item type {ROAD_ITEM_TYPE_ID}, found {item_type_id}"
        )

    uid = struct.unpack_from("<Q", data, 4)[0]
    minimums = struct.unpack_from("<5f", data, 12)
    maximums = struct.unpack_from("<5f", data, 32)
    flags = struct.unpack_from("<I", data, 52)[0]
    view_distance_raw = data[56]
    prefix = ItemPrefix(
        item_type_id=item_type_id,
        uid=uid,
        kdop_minimums=minimums,
        kdop_maximums=maximums,
        flags=flags,
        view_distance_raw=view_distance_raw,
    )

    road_flags = (
        data[COMMON_ITEM_PREFIX_SIZE],
        data[COMMON_ITEM_PREFIX_SIZE + 1],
        data[COMMON_ITEM_PREFIX_SIZE + 2],
        data[COMMON_ITEM_PREFIX_SIZE + 3],
    )
    road_type_raw = struct.unpack_from("<Q", data, ROAD_TYPE_TOKEN_OFFSET)[0]
    road_type = decode_token(road_type_raw)

    backward_node_uid, forward_node_uid = struct.unpack_from(
        "<2Q", data, ROAD_NODE_UIDS_OFFSET
    )
    cached_length = struct.unpack_from("<f", data, ROAD_LENGTH_OFFSET)[0]
    if not math.isfinite(cached_length):
        raise MapFormatError("Road cached length is not a finite float")

    next_item_offset = item_offset + ROAD_ITEM_SIZE
    next_item_type_id = None
    if len(data) >= ROAD_ITEM_SIZE + 4:
        next_item_type_id = struct.unpack_from("<I", data, ROAD_ITEM_SIZE)[0]

    return RoadItemPrefix(
        prefix=prefix,
        road_flags=road_flags,
        road_type_raw=road_type_raw,
        road_type=road_type,
        backward_node_uid=backward_node_uid,
        forward_node_uid=forward_node_uid,
        cached_length_meters=cached_length,
        item_offset=item_offset,
        next_item_offset=next_item_offset,
        next_item_type_id=next_item_type_id,
    )


def read_road_after_first_cut_plane(path: Path) -> RoadItemPrefix:
    """Read the Road item immediately following the first Cut Plane in a file.

    This helper is intentionally specific to the observed sample sequence.
    It discovers the Road offset from the Cut Plane node list rather than
    hard-coding the observed 0x61 offset.
    """
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")

    file_size = path.stat().st_size
    with path.open("rb") as stream:
        header_and_count = stream.read(20)

    if len(header_and_count) != 20:
        raise MapFormatError(f"{path}: file is too small to contain an item count")

    header = parse_map_header(header_and_count)
    if header.game_id != "euro2":
        raise MapFormatError(
            f"{path}: expected euro2 map data, found {header.game_id!r}"
        )
    item_count = struct.unpack_from("<I", header_and_count, 16)[0]
    if item_count < 2:
        raise MapFormatError(
            f"{path}: at least two items are required; found {item_count}"
        )

    cut_plane = read_first_cut_plane(path)
    road_offset = cut_plane.next_item_offset
    if cut_plane.next_item_type_id != ROAD_ITEM_TYPE_ID:
        raise MapFormatError(
            f"{path}: first item after Cut Plane is type "
            f"{cut_plane.next_item_type_id}, not Road ({ROAD_ITEM_TYPE_ID})"
        )

    bytes_to_read = ROAD_ITEM_SIZE + 4
    with path.open("rb") as stream:
        stream.seek(road_offset)
        road_data = stream.read(bytes_to_read)

    try:
        return parse_road_item_prefix(
            road_data, file_size=file_size, item_offset=road_offset
        )
    except MapFormatError as exc:
        raise MapFormatError(f"{path}: {exc}") from exc
