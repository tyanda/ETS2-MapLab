"""Command-line interface for ETS2 MapLab."""

from __future__ import annotations

import argparse
from pathlib import Path

from ets2_maplab.inspect import inspect_file
from ets2_maplab.parser import (
    format_base_inventory,
    format_base_json,
    read_base_section,
    read_first_cut_plane,
    read_item_section_prefix,
    read_map_header,
    read_road_after_first_cut_plane,
)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="ets2-maplab",
        description="Inspect extracted ETS2 map files without modifying them.",
    )
    subparsers = parser.add_subparsers(dest="command", required=True)

    inspect_parser = subparsers.add_parser(
        "inspect", help="Inspect binary file metadata."
    )
    inspect_parser.add_argument("path", type=Path, help="File to inspect.")
    inspect_parser.add_argument(
        "--preview-bytes",
        type=int,
        default=64,
        help="Number of initial bytes to display as hex (default: 64).",
    )

    header_parser = subparsers.add_parser(
        "header", help="Decode the common 16-byte map-file header."
    )
    header_parser.add_argument("path", type=Path, help="Map file to inspect.")

    item_parser = subparsers.add_parser(
        "item-prefix",
        help="Inspect the common prefix of the first .base/.aux/.snd item.",
    )
    item_parser.add_argument("path", type=Path, help="Sector item file to inspect.")

    cut_plane_parser = subparsers.add_parser(
        "cut-plane",
        help="Decode the first Cut Plane item in a .base sector file.",
    )
    cut_plane_parser.add_argument("path", type=Path, help="Sector .base file.")

    road_parser = subparsers.add_parser(
        "road-after-cut-plane",
        help="Decode the Road item immediately following the first Cut Plane.",
    )
    road_parser.add_argument("path", type=Path, help="Sector .base file.")

    base_parser = subparsers.add_parser(
        "base-analyze",
        help="Walk .base items, read Nodes and build a Road graph.",
    )
    base_parser.add_argument("path", type=Path, help="Sector .base file.")
    base_parser.add_argument(
        "--json",
        action="store_true",
        help="Write the complete analysis as JSON.",
    )

    return parser


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()

    if args.command == "inspect":
        if args.preview_bytes < 0:
            parser.error("--preview-bytes must be zero or greater")
        try:
            print(inspect_file(args.path, preview_bytes=args.preview_bytes))
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\n")
        return 0

    if args.command == "header":
        try:
            header = read_map_header(args.path)
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\n")

        print(f"File: {args.path.name}")
        print(f"Core map version: {header.core_map_version}")
        print(f"Game ID: {header.game_id}")
        print(f"Game ID raw (u64): 0x{header.game_id_raw:016X}")
        print(f"Game map version: {header.game_map_version}")
        return 0

    if args.command == "item-prefix":
        try:
            result = read_item_section_prefix(args.path)
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\n")

        print(f"File: {args.path.name}")
        print(f"Item count: {result.item_count}")
        if result.first_item is None:
            print("First item: none")
            return 0

        assert result.first_item_offset is not None
        item = result.first_item
        print(f"First item offset: 0x{result.first_item_offset:08X}")
        print(f"Item type ID: {item.item_type_id} (0x{item.item_type_id:08X})")
        print(f"UID: 0x{item.uid:016X}")
        print(f"k-DOP minimums: {item.kdop_minimums}")
        print(f"k-DOP maximums: {item.kdop_maximums}")
        print(f"Flags: 0x{item.flags:08X}")
        print(
            f"View distance: {item.view_distance_meters:g} m "
            f"(raw={item.view_distance_raw})"
        )
        print("Item-specific payload: not parsed")
        return 0

    if args.command == "cut-plane":
        try:
            result = read_first_cut_plane(args.path)
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\n")

        print(f"File: {args.path.name}")
        print(f"Item type: Cut Plane ({result.prefix.item_type_id})")
        print(f"Item UID: 0x{result.prefix.uid:016X}")
        print(f"Node count: {result.node_count}")
        for index, uid in enumerate(result.node_uids):
            print(f"Node {index}: 0x{uid:016X}")
        print(f"One side only: {result.one_side_only}")
        print(f"Rotated limits: {result.rotated_limits}")
        print(f"Start node angle: {result.start_node_angle_degrees:g} deg")
        print(f"End node angle: {result.end_node_angle_degrees:g} deg")
        print(f"Next item offset: 0x{result.next_item_offset:08X}")
        if result.next_item_type_id is None:
            print("Next item type: unavailable")
        else:
            print(f"Next item type ID: {result.next_item_type_id}")
        return 0

    if args.command == "road-after-cut-plane":
        try:
            result = read_road_after_first_cut_plane(args.path)
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\n")

        print(f"File: {args.path.name}")
        print(f"Road item offset: 0x{result.item_offset:08X}")
        print(f"Road UID: 0x{result.prefix.uid:016X}")
        print(f"Road type: {result.road_type or '(empty token)'}")
        print(f"Backward node UID: 0x{result.backward_node_uid:016X}")
        print(f"Forward node UID: 0x{result.forward_node_uid:016X}")
        print(f"Cached length: {result.cached_length_meters:.3f} m")
        road_flags = " ".join(f"{value:02X}" for value in result.road_flags)
        print(f"Road flags bytes: {road_flags}")
        print(f"Next item offset: 0x{result.next_item_offset:08X}")
        if result.next_item_type_id is None:
            print("Next item type: unavailable")
        else:
            print(f"Next item type ID: {result.next_item_type_id}")
        print("Road .data payload: not parsed")
        return 0

    if args.command == "base-analyze":
        try:
            section = read_base_section(args.path)
        except (OSError, ValueError) as exc:
            parser.exit(2, f"error: {exc}\\n")
        if args.json:
            print(format_base_json(section))
        else:
            print(format_base_inventory(section))
        return 0

    return 2
