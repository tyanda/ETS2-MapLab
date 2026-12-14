"""Parser for the common 16-byte ETS2/ATS map-file header.

The layout is based on reverse-engineered community documentation and is
validated against the user's extracted map-format-907 sample. It is not an
official SCS specification.
"""

from __future__ import annotations

import struct
from dataclasses import dataclass
from pathlib import Path

HEADER_SIZE = 16
_TOKEN_CHARSET = "\0" + "0123456789" + "abcdefghijklmnopqrstuvwxyz" + "_"


class MapFormatError(ValueError):
    """Raised when map binary data does not match the supported layout."""


@dataclass(frozen=True, slots=True)
class MapHeader:
    """Decoded common header present in .mbd/.base/.aux/.snd/.data files."""

    core_map_version: int
    game_id: str
    game_map_version: int
    game_id_raw: int


def decode_token(value: int) -> str:
    """Decode an unsigned 64-bit Prism token using its base-38 alphabet."""
    if not 0 <= value <= 0xFFFFFFFFFFFFFFFF:
        raise ValueError("token value must fit in an unsigned 64-bit integer")
    if value == 0:
        return ""

    chars: list[str] = []
    while value:
        value, digit = divmod(value, len(_TOKEN_CHARSET))
        chars.append(_TOKEN_CHARSET[digit])

    if len(chars) > 12:
        raise MapFormatError("token exceeds the documented 12-character limit")

    return "".join(chars)


def parse_map_header(data: bytes) -> MapHeader:
    """Parse a common 16-byte map header from a bytes-like sample."""
    if len(data) < HEADER_SIZE:
        raise MapFormatError(
            f"map header requires {HEADER_SIZE} bytes; received {len(data)}"
        )

    core_map_version = struct.unpack_from("<I", data, 0)[0]
    game_id_raw = struct.unpack_from("<Q", data, 4)[0]
    game_map_version = struct.unpack_from("<I", data, 12)[0]

    return MapHeader(
        core_map_version=core_map_version,
        game_id=decode_token(game_id_raw),
        game_map_version=game_map_version,
        game_id_raw=game_id_raw,
    )


def read_map_header(path: Path) -> MapHeader:
    """Read and parse only the first 16 bytes of a map file."""
    if not path.exists():
        raise FileNotFoundError(path)
    if not path.is_file():
        raise ValueError(f"Not a regular file: {path}")

    with path.open("rb") as stream:
        header_bytes = stream.read(HEADER_SIZE)

    try:
        return parse_map_header(header_bytes)
    except MapFormatError as exc:
        raise MapFormatError(f"{path}: {exc}") from exc
