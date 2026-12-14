"""Safe reader for the common prefix of the first sector item.

The item-specific payload is deliberately not parsed here. Each item type has
its own variable-length layout, so a generic reader must not guess where the
next item begins.
"""

from __future__ import annotations

import struct
from dataclasses import dataclass
from pathlib import Path

from ets2_maplab.parser.header import HEADER_SIZE, MapFormatError, MapHeader, parse_map_header

ITEM_COUNT_OFFSET = HEADER_SIZE
ITEM_PREFIX_OFFSET = HEADER_SIZE + 4
KDOP_FLOAT_COUNT = 5
KDOP_SIZE = KDOP_FLOAT_COUNT * 2 * 4
COMMON_ITEM_PREFIX_SIZE = 4 + 8 + KDOP_SIZE + 4 + 1
MIN_ITEM_SECTION_SIZE = ITEM_PREFIX_OFFSET + COMMON_ITEM_PREFIX_SIZE


@dataclass(frozen=True, slots=True)
class ItemPrefix:
    """Common metadata at the start of one map item."""

    item_type_id: int
    uid: int
    kdop_minimums: tuple[float, float, float, float, float]
    kdop_maximums: tuple[float, float, float, float, float]
    flags: int
    view_distance_raw: int

    @property
    def view_distance_meters(self) -> float:
        """Return the fixed-point view distance in metres."""
        return self.view_distance_raw / 10.0


@dataclass(frozen=True, slots=True)
class ItemSectionPrefix:
    """Header and item count, plus the first item's common metadata if present."""

    map_header: MapHeader
    item_count: int
    first_item: ItemPrefix | None
    first_item_offset: int | None


def parse_item_section_prefix(
    data: bytes, *, file_size: int | None = None
) -> ItemSectionPrefix:
    """Parse the item count and common prefix of the first item.

    The byte buffer only needs to contain the first 77 bytes. file_size may be
    supplied separately so the item count can be checked without loading the
    full sector file into memory.
    """
    header = parse_map_header(data)

    if len(data) < ITEM_PREFIX_OFFSET:
        raise MapFormatError(
            f"item section requires at least {ITEM_PREFIX_OFFSET} bytes; "
            f"received {len(data)}"
        )

    actual_file_size = len(data) if file_size is None else file_size
    if actual_file_size < ITEM_PREFIX_OFFSET:
        raise MapFormatError("file is too small to contain an item count")

    item_count = struct.unpack_from("<I", data, ITEM_COUNT_OFFSET)[0]
    available_after_count = actual_file_size - ITEM_PREFIX_OFFSET
    minimum_required = item_count * COMMON_ITEM_PREFIX_SIZE

    if minimum_required > available_after_count:
        raise MapFormatError(
            f"item_count={item_count} cannot fit in {actual_file_size} bytes; "
            f"at least {minimum_required} item bytes are required"
        )

    if item_count == 0:
        return ItemSectionPrefix(header, item_count, None, None)

    required_prefix_size = ITEM_PREFIX_OFFSET + COMMON_ITEM_PREFIX_SIZE
    if len(data) < required_prefix_size:
        raise MapFormatError(
            f"first item prefix requires {required_prefix_size} bytes; "
            f"received {len(data)}"
        )

    offset = ITEM_PREFIX_OFFSET
    item_type_id = struct.unpack_from("<I", data, offset)[0]
    uid = struct.unpack_from("<Q", data, offset + 4)[0]
    kdop_offset = offset + 12

    minimums = struct.unpack_from("<5f", data, kdop_offset)
    maximums = struct.unpack_from("<5f", data, kdop_offset + 20)
    flags = struct.unpack_from("<I", data, kdop_offset + 40)[0]
    view_distance_raw = data[kdop_offset + 44]

    first_item = ItemPrefix(
        item_type_id=item_type_id,
        uid=uid,
        kdop_minimums=minimums,
        kdop_maximums=maximums,
        flags=flags,
        view_distance_raw=view_distance_raw,
    )
    return ItemSectionPrefix(header, item_count, first_item, offset)


def read_item_section_prefix(path: Path) -> ItemSectionPrefix:
    """Read only enough bytes to inspect the first item of a sector file."""
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")

    file_size = path.stat().st_size
    with path.open("rb") as stream:
        prefix = stream.read(MIN_ITEM_SECTION_SIZE)

    try:
        return parse_item_section_prefix(prefix, file_size=file_size)
    except MapFormatError as exc:
        raise MapFormatError(f"{path}: {exc}") from exc
