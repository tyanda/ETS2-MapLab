"""Decoder for the Cut Plane item payload (item type 8).

The supported payload layout is based on the community map-format notes:
u32 node_count followed by node_count unsigned 64-bit node UIDs.
The common k-DOP prefix is decoded by parser.items.
"""

from __future__ import annotations

import struct
from dataclasses import dataclass
from pathlib import Path

from ets2_maplab.parser.header import MapFormatError
from ets2_maplab.parser.items import (
    COMMON_ITEM_PREFIX_SIZE,
    ItemPrefix,
    parse_item_section_prefix,
)

CUT_PLANE_ITEM_TYPE_ID = 8


@dataclass(frozen=True, slots=True)
class CutPlaneItem:
    """Decoded first Cut Plane item and its node references."""

    prefix: ItemPrefix
    node_count: int
    node_uids: tuple[int, ...]
    payload_offset: int
    next_item_offset: int
    next_item_type_id: int | None

    @property
    def one_side_only(self) -> bool:
        return bool(self.prefix.flags & 0x1)

    @property
    def rotated_limits(self) -> bool:
        return bool(self.prefix.flags & 0x2)

    @property
    def start_node_angle_degrees(self) -> float:
        raw = (self.prefix.flags >> 16) & 0xFF
        signed = raw if raw < 0x80 else raw - 0x100
        return signed / 3.0

    @property
    def end_node_angle_degrees(self) -> float:
        raw = (self.prefix.flags >> 24) & 0xFF
        signed = raw if raw < 0x80 else raw - 0x100
        return signed / 3.0


def parse_cut_plane_item(
    data: bytes, *, file_size: int | None = None
) -> CutPlaneItem:
    """Parse the first Cut Plane item without interpreting following items."""
    section = parse_item_section_prefix(data, file_size=file_size)

    if section.first_item is None or section.first_item_offset is None:
        raise MapFormatError("sector file contains no first item")

    prefix = section.first_item
    if prefix.item_type_id != CUT_PLANE_ITEM_TYPE_ID:
        raise MapFormatError(
            f"expected first item type {CUT_PLANE_ITEM_TYPE_ID} (Cut Plane), "
            f"found {prefix.item_type_id}"
        )

    payload_offset = section.first_item_offset + COMMON_ITEM_PREFIX_SIZE
    count_end = payload_offset + 4
    if len(data) < count_end:
        raise MapFormatError(
            f"Cut Plane node count requires bytes through offset {count_end}; "
            f"received {len(data)}"
        )

    node_count = struct.unpack_from("<I", data, payload_offset)[0]
    node_bytes_size = node_count * 8
    next_item_offset = count_end + node_bytes_size
    actual_file_size = len(data) if file_size is None else file_size

    if next_item_offset > actual_file_size:
        raise MapFormatError(
            f"Cut Plane declares {node_count} node UIDs, requiring "
            f"{node_bytes_size} bytes beyond the node-count field"
        )

    if len(data) < next_item_offset:
        raise MapFormatError(
            f"Cut Plane node UID array ends at {next_item_offset}; "
            f"only {len(data)} bytes were provided"
        )

    node_uids = tuple(
        struct.unpack_from(f"<{node_count}Q", data, count_end)
    ) if node_count else ()

    next_item_type_id = None
    if len(data) >= next_item_offset + 4:
        next_item_type_id = struct.unpack_from(
            "<I", data, next_item_offset
        )[0]

    return CutPlaneItem(
        prefix=prefix,
        node_count=node_count,
        node_uids=node_uids,
        payload_offset=payload_offset,
        next_item_offset=next_item_offset,
        next_item_type_id=next_item_type_id,
    )


def read_first_cut_plane(path: Path) -> CutPlaneItem:
    """Read only enough bytes to decode the first Cut Plane item."""
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")

    file_size = path.stat().st_size
    prefix_size = 20 + COMMON_ITEM_PREFIX_SIZE

    with path.open("rb") as stream:
        prefix = stream.read(prefix_size)
        section = parse_item_section_prefix(prefix, file_size=file_size)

        if section.first_item is None or section.first_item.item_type_id != CUT_PLANE_ITEM_TYPE_ID:
            return parse_cut_plane_item(prefix, file_size=file_size)

        payload_offset = prefix_size
        count_bytes = stream.read(4)
        if len(count_bytes) != 4:
            raise MapFormatError(f"{path}: missing Cut Plane node count")

        node_count = struct.unpack("<I", count_bytes)[0]
        if node_count > (file_size - payload_offset - 4) // 8:
            raise MapFormatError(
                f"{path}: Cut Plane node_count={node_count} exceeds file bounds"
            )

        node_bytes = stream.read(node_count * 8)
        next_type_bytes = stream.read(4)

    data = prefix + count_bytes + node_bytes + next_type_bytes
    try:
        return parse_cut_plane_item(data, file_size=file_size)
    except MapFormatError as exc:
        raise MapFormatError(f"{path}: {exc}") from exc
