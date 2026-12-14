"""Command-line interface for ETS2 MapLab."""

from __future__ import annotations

import argparse
from pathlib import Path

from ets2_maplab.inspect import inspect_file
from ets2_maplab.parser import read_map_header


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

    return 2
