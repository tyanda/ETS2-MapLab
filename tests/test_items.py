import struct
from pathlib import Path

import pytest

from ets2_maplab.parser import (
    COMMON_ITEM_PREFIX_SIZE,
    MapFormatError,
    parse_item_section_prefix,
    read_item_section_prefix,
)

HEADER = bytes.fromhex("8b030000610475000000000003000000")


def make_item_section() -> bytes:
    item = struct.pack("<IQ", 8, 0x0123456789ABCDEF)
    item += struct.pack("<5f", 1.0, 2.0, 3.0, 4.0, 5.0)
    item += struct.pack("<5f", 6.0, 7.0, 8.0, 9.0, 10.0)
    item += struct.pack("<IB", 0x12345678, 40)
    assert len(item) == COMMON_ITEM_PREFIX_SIZE
    return HEADER + struct.pack("<I", 1) + item


def test_parse_item_section_prefix() -> None:
    result = parse_item_section_prefix(make_item_section())

    assert result.map_header.game_id == "euro2"
    assert result.item_count == 1
    assert result.first_item_offset == 20
    assert result.first_item is not None
    assert result.first_item.item_type_id == 8
    assert result.first_item.uid == 0x0123456789ABCDEF
    assert result.first_item.kdop_minimums == (1, 2, 3, 4, 5)
    assert result.first_item.kdop_maximums == (6, 7, 8, 9, 10)
    assert result.first_item.flags == 0x12345678
    assert result.first_item.view_distance_raw == 40
    assert result.first_item.view_distance_meters == 4.0


def test_parse_empty_item_section() -> None:
    result = parse_item_section_prefix(HEADER + struct.pack("<I", 0))

    assert result.item_count == 0
    assert result.first_item is None
    assert result.first_item_offset is None


def test_parse_rejects_truncated_first_item() -> None:
    with pytest.raises(MapFormatError, match="first item prefix requires"):
        parse_item_section_prefix(
            make_item_section()[:-1], file_size=len(make_item_section())
        )


def test_parse_rejects_impossible_item_count() -> None:
    data = HEADER + struct.pack("<I", 1000)

    with pytest.raises(MapFormatError, match="cannot fit"):
        parse_item_section_prefix(data, file_size=len(data))


def test_read_item_section_prefix(tmp_path: Path) -> None:
    sample = tmp_path / "sample.base"
    sample.write_bytes(make_item_section() + b"\x00" * 2048)

    result = read_item_section_prefix(sample)

    assert result.item_count == 1
    assert result.first_item is not None
    assert result.first_item.item_type_id == 8
