"""Read-only binary inspection helpers; no file-format assumptions are made."""

from __future__ import annotations

from pathlib import Path


def inspect_file(path: Path, *, preview_bytes: int = 64) -> str:
    """Return file size and a hexadecimal/ASCII preview."""
    if preview_bytes < 0:
        raise ValueError("preview_bytes must be zero or greater")
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")
    with path.open("rb") as stream:
        preview = stream.read(preview_bytes)
    size = path.stat().st_size
    hex_preview = preview.hex(" ") if preview else "(empty)"
    ascii_preview = "".join(chr(byte) if 32 <= byte <= 126 else "." for byte in preview)
    return (
        f"File: {path.name}\n"
        f"Size: {size} bytes\n"
        f"Preview ({len(preview)} bytes): {hex_preview}\n"
        f"ASCII: {ascii_preview}"
    )
