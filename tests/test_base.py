import struct

import pytest

from ets2_maplab.parser.base import (
    ITEM_TYPES,
    NODE_SIZE,
    UnsupportedItemTypeError,
    parse_base_section,
)
from ets2_maplab.parser.header import MapFormatError

HEADER = bytes.fromhex("8b030000610475000000000003000000")
TOKEN_EURO2 = struct.pack("<Q", 0x0000000000750461)
NODE_A = 0x1111222233334444
NODE_B = 0x5555666677778888
ROAD_UID = 0xABCDEF0123456789


def common_item(type_id: int, uid: int) -> bytes:
    return (
        struct.pack("<IQ", type_id, uid)
        + struct.pack("<5f", 1, 2, 3, 4, 5)
        + struct.pack("<5f", 6, 7, 8, 9, 10)
        + struct.pack("<IB", 0, 40)
    )


def road_record() -> bytes:
    flags = bytes((0x12, 0x34, 0x56, 0x78))
    tokens_before_profiles = TOKEN_EURO2 * 9
    profile_block = (
        TOKEN_EURO2
        + struct.pack("<f", 1.25)
        + TOKEN_EURO2
        + struct.pack("<f", 2.5)
    )
    tokens_after_profiles = TOKEN_EURO2 * 3
    railing = TOKEN_EURO2 + struct.pack("<h", 100)
    railing += TOKEN_EURO2 + struct.pack("<h", -100)
    railings = railing * 3
    heights = struct.pack("<2i", 100, -200)
    nodes = struct.pack("<2Q", NODE_A, NODE_B)
    length = struct.pack("<f", 123.5)
    return (
        common_item(3, ROAD_UID)
        + flags
        + tokens_before_profiles
        + profile_block
        + tokens_after_profiles
        + railings
        + heights
        + nodes
        + length
    )


def node_record(
    uid: int,
    position: tuple[int, int, int],
    backward_item: int,
    forward_item: int,
) -> bytes:
    # Quaternion on disk is WXYZ. Positions are signed fixed-point values / 256.
    return struct.pack(
        "<Q3i4f2QI",
        uid,
        *position,
        1.0,
        0.0,
        0.0,
        0.0,
        backward_item,
        forward_item,
        0,
    )


def make_sector(*, trailing: bytes = b"") -> bytes:
    cut_plane = common_item(8, 0x100) + struct.pack("<I2Q", 2, NODE_A, NODE_B)
    road = road_record()
    nodes = (
        node_record(NODE_A, (256, 512, -256), 0, ROAD_UID)
        + node_record(NODE_B, (512, 512, -512), ROAD_UID, 0)
    )
    return (
        HEADER
        + struct.pack("<I", 2)
        + cut_plane
        + road
        + struct.pack("<I", 2)
        + nodes
        + struct.pack("<I", 0)
        + trailing
    )


def test_parse_base_walks_items_nodes_and_builds_graph() -> None:
    data = make_sector()
    section = parse_base_section(data)

    assert len(section.items) == 2
    assert section.items[0].type_name == "CutPlane"
    assert section.items[0].offset == 20
    assert section.items[0].end_offset == 0x61
    assert section.items[1].type_name == "Road"
    assert section.items[1].offset == 0x61
    assert section.items[1].end_offset == 0x16E
    assert section.items[1].size == 269
    assert section.node_count_offset == 0x16E
    assert section.node_data_offset == 0x172
    assert section.vis_area_child_count_offset == 0x1E2
    assert section.vis_area_child_data_offset == 0x1E6

    assert len(section.nodes) == 2
    assert section.nodes[0].uid == NODE_A
    assert section.nodes[0].position == (1.0, 2.0, -1.0)
    assert (
        section.nodes[0].rotation_x,
        section.nodes[0].rotation_y,
        section.nodes[0].rotation_z,
        section.nodes[0].rotation_w,
    ) == (0.0, 0.0, 0.0, 1.0)

    counts = section.item_type_counts
    assert len(counts) == 35
    assert counts["CutPlane"] == 1
    assert counts["Road"] == 1
    assert counts["Terrain"] == 0

    graph = section.road_graph()
    assert len(graph.edges) == 1
    assert graph.edges[0].road_uid == ROAD_UID
    assert graph.edges[0].backward_node_uid == NODE_A
    assert graph.edges[0].forward_node_uid == NODE_B
    assert graph.edges[0].length_meters == 123.5
    assert graph.edges[0].start_position == (1.0, 2.0, -1.0)
    assert graph.edges[0].end_position == (2.0, 2.0, -2.0)
    assert graph.diagnostics == ()


def test_unknown_type_stops_at_exact_offset() -> None:
    data = HEADER + struct.pack("<II", 1, 0xDEADBEEF)

    with pytest.raises(
        UnsupportedItemTypeError,
        match=r"unknown item type ID 3735928559 .* at 0x14",
    ):
        parse_base_section(data)


def test_truncated_road_fails_without_advancing_to_next_record() -> None:
    data = HEADER + struct.pack("<I", 1) + road_record()[:-1]

    with pytest.raises(MapFormatError, match="truncated Road record"):
        parse_base_section(data)


def test_trailing_bytes_are_rejected() -> None:
    with pytest.raises(MapFormatError, match="unexpected trailing bytes"):
        parse_base_section(make_sector(trailing=b"\xAA"))


def test_duplicate_node_uid_is_rejected() -> None:
    duplicated = node_record(NODE_A, (0, 0, 0), 0, 0) * 2
    data = HEADER + struct.pack("<I", 0) + struct.pack("<I", 2) + duplicated
    data += struct.pack("<I", 0)

    with pytest.raises(MapFormatError, match="duplicate node UID"):
        parse_base_section(data)


def test_road_graph_reports_missing_node_references() -> None:
    data = HEADER + struct.pack("<I", 1) + road_record()
    data += struct.pack("<II", 0, 0)
    section = parse_base_section(data)

    graph = section.road_graph()

    assert len(graph.edges) == 1
    assert len(graph.diagnostics) == 2
    assert "missing backward Node" in graph.diagnostics[0]
    assert "missing forward Node" in graph.diagnostics[1]


def test_trajectory_consumes_common_prefix_before_its_payload() -> None:
    # Empty Trajectory: k-DOP prefix, node refs, access rule, rules, checkpoints, tags.
    trajectory = common_item(0x29, 0x9988776655443322)
    trajectory += struct.pack("<I", 0)  # nodes
    trajectory += TOKEN_EURO2  # access rule token
    trajectory += struct.pack("<I", 0)  # rules
    trajectory += struct.pack("<I", 0)  # checkpoints
    trajectory += struct.pack("<I", 0)  # tags
    data = HEADER + struct.pack("<I", 1) + trajectory
    data += struct.pack("<II", 0, 0)  # nodes and visibility-area children

    section = parse_base_section(data)

    assert len(section.items) == 1
    assert section.items[0].type_id == 0x29
    assert len(section.nodes) == 0
    assert section.items[0].size > 57
    assert NODE_SIZE == 56


def test_item_type_registry_contains_known_serializer_ids() -> None:
    assert len(ITEM_TYPES) == 35
    assert ITEM_TYPES[0x03] == "Road"
    assert ITEM_TYPES[0x31] == "Gate"
