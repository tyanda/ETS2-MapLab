from pathlib import Path
import struct

import pytest

from ets2_maplab.parser import (
    CUT_PLANE_ITEM_TYPE_ID,
    MapFormatError,
    parse_cut_plane_item,
    read_first_cut_plane,
)

HEADER = bytes.fromhex("8b030000610475000000000003000000")


def make_cut_plane_section() -> bytes:
    item_prefix = struct.pack("<IQ", CUT_PLANE_ITEM_TYPE_ID, 0x1122334455667788)
    item_prefix += struct.pack("<5f", 1, 2, 3, 4, 5)
    item_prefix += struct.pack("<5f", 6, 7, 8, 9, 10)
    item_prefix += struct.pack("<IB", 0x00000003, 40)
    payload = struct.pack("<IQQ", 2, 0x0102030405060708, 0x1112131415161718)
    next_item = struct.pack("<I", 3)
    return HEADER + struct.pack("<I", 2) + item_prefix + payload + next_item + b"\x00" * 100


def test_parse_cut_plane_item() -> None:
    data = make_cut_plane_section()
    result = parse_cut_plane_item(data)

    assert result.prefix.item_type_id == CUT_PLANE_ITEM_TYPE_ID
    assert result.node_count == 2
    assert result.node_uids == (
        0x0102030405060708,
        0x1112131415161718,
    )
    assert result.one_side_only is True
    assert result.rotated_limits is True
    assert result.start_node_angle_degrees == 0
    assert result.end_node_angle_degrees == 0
    assert result.next_item_offset == 20 + 57 + 4 + 16
    assert result.next_item_type_id == 3


def test_parse_cut_plane_rejects_wrong_item_type() -> None:
    data = bytearray(make_cut_plane_section())
    struct.pack_into("<I", data, 20, 2)

    with pytest.raises(MapFormatError, match="expected first item type"):
        parse_cut_plane_item(bytes(data))


def test_parse_cut_plane_rejects_truncated_node_uids() -> None:
    data = make_cut_plane_section()
    with pytest.raises(MapFormatError, match="only .* bytes were provided"):
        parse_cut_plane_item(data[:20 + 57 + 4 + 8], file_size=len(data))


def test_parse_cut_plane_rejects_node_count_past_file() -> None:
    data = bytearray(make_cut_plane_section())
    struct.pack_into("<I", data, 20 + 57, 0xFFFFFFFF)

    with pytest.raises(MapFormatError, match="exceeds file bounds|requiring"):
        parse_cut_plane_item(bytes(data), file_size=len(data))


def test_read_first_cut_plane(tmp_path: Path) -> None:
    sample = tmp_path / "sample.base"
    sample.write_bytes(make_cut_plane_section())

    result = read_first_cut_plane(sample)

    assert result.node_count == 2
    assert result.next_item_type_id == 3
