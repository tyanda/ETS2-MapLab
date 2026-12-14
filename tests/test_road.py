import struct
from pathlib import Path

import pytest

from ets2_maplab.parser import (
    ROAD_ITEM_SIZE,
    ROAD_LENGTH_OFFSET,
    ROAD_NODE_UIDS_OFFSET,
    MapFormatError,
    parse_road_item_prefix,
    read_road_after_first_cut_plane,
)

HEADER = bytes.fromhex("8b030000610475000000000003000000")
CUT_PLANE_UIDS = (0x002935DEF3E02ED8, 0x002935DE17C02ED9)
TOKEN_BYTES = struct.pack("<Q", 0x0000000000750461)


def make_common_item(item_type: int, uid: int) -> bytes:
    return (
        struct.pack("<IQ", item_type, uid)
        + struct.pack("<5f", 1, 2, 3, 4, 5)
        + struct.pack("<5f", 6, 7, 8, 9, 10)
        + struct.pack("<IB", 0, 40)
    )


def make_road_record() -> bytes:
    road_flags = bytes((0x12, 0x34, 0x56, 0x78))
    tokens_before_profiles = TOKEN_BYTES * 9
    profile_block = (
        TOKEN_BYTES
        + struct.pack("<f", 1.25)
        + TOKEN_BYTES
        + struct.pack("<f", 2.5)
    )
    tokens_after_profiles = TOKEN_BYTES * 3
    railing_entry = TOKEN_BYTES + struct.pack("<h", 100)
    railing_entry += TOKEN_BYTES + struct.pack("<h", -100)
    railings = railing_entry * 3
    heights = struct.pack("<2i", 100, -200)
    nodes = struct.pack("<2Q", 0x1111222233334444, 0x5555666677778888)
    length = struct.pack("<f", 123.5)

    record = (
        make_common_item(3, 0xABCDEF0123456789)
        + road_flags
        + tokens_before_profiles
        + profile_block
        + tokens_after_profiles
        + railings
        + heights
        + nodes
        + length
    )
    assert len(record) == ROAD_ITEM_SIZE
    return record


def make_sector_with_cut_plane_and_road() -> bytes:
    cut_plane_payload = struct.pack("<I2Q", 2, *CUT_PLANE_UIDS)
    cut_plane = make_common_item(8, 0x100) + cut_plane_payload
    road = make_road_record()
    following_item_type = struct.pack("<I", 2)
    return (
        HEADER
        + struct.pack("<I", 2)
        + cut_plane
        + road
        + following_item_type
        + bytes(64)
    )


def test_parse_road_item_prefix() -> None:
    result = parse_road_item_prefix(make_road_record() + struct.pack("<I", 9))

    assert result.prefix.item_type_id == 3
    assert result.prefix.uid == 0xABCDEF0123456789
    assert result.road_flags == (0x12, 0x34, 0x56, 0x78)
    assert result.road_type == "euro2"
    assert result.backward_node_uid == 0x1111222233334444
    assert result.forward_node_uid == 0x5555666677778888
    assert result.cached_length_meters == 123.5
    assert result.next_item_offset == ROAD_ITEM_SIZE
    assert result.next_item_type_id == 9


def test_road_layout_offsets_are_consistent() -> None:
    assert ROAD_NODE_UIDS_OFFSET == 249
    assert ROAD_LENGTH_OFFSET == 265
    assert ROAD_ITEM_SIZE == 269


def test_parse_road_rejects_wrong_item_type() -> None:
    data = bytearray(make_road_record())
    struct.pack_into("<I", data, 0, 8)

    with pytest.raises(MapFormatError, match="expected Road item type"):
        parse_road_item_prefix(bytes(data))


def test_parse_road_rejects_truncated_record() -> None:
    with pytest.raises(MapFormatError, match="requires 269 bytes"):
        parse_road_item_prefix(make_road_record()[:-1])


def test_parse_road_rejects_non_finite_length() -> None:
    data = bytearray(make_road_record())
    struct.pack_into("<f", data, ROAD_LENGTH_OFFSET, float("nan"))

    with pytest.raises(MapFormatError, match="not a finite float"):
        parse_road_item_prefix(bytes(data))


def test_read_road_after_first_cut_plane(tmp_path: Path) -> None:
    sample = tmp_path / "sample.base"
    sample.write_bytes(make_sector_with_cut_plane_and_road())

    result = read_road_after_first_cut_plane(sample)

    assert result.item_offset == 20 + 57 + 4 + 16
    assert result.prefix.uid == 0xABCDEF0123456789
    assert result.backward_node_uid == 0x1111222233334444
    assert result.forward_node_uid == 0x5555666677778888
    assert result.cached_length_meters == 123.5
    assert result.next_item_type_id == 2


def test_read_road_rejects_non_road_after_cut_plane(tmp_path: Path) -> None:
    data = bytearray(make_sector_with_cut_plane_and_road())
    road_offset = 20 + 57 + 4 + 16
    struct.pack_into("<I", data, road_offset, 2)
    sample = tmp_path / "sample.base"
    sample.write_bytes(data)

    with pytest.raises(MapFormatError, match="not Road"):
        read_road_after_first_cut_plane(sample)
