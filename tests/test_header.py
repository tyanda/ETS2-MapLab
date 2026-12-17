from pathlib import Path

import pytest

from ets2_maplab.parser import (
    MapFormatError,
    decode_token,
    parse_map_header,
    read_map_header,
)

SAMPLE_HEADER = bytes.fromhex("8b030000610475000000000003000000")


def test_decode_game_id_token() -> None:
    assert decode_token(0x0000000000750461) == "euro2"



def test_decode_prism_tokens_matches_known_token_values() -> None:
    # Values are cross-checked against TruckLib.Token.StringToToken.
    assert decode_token(0x0000000000024CEB) == "ger1"
    assert decode_token(0x0000000000750461) == "euro2"

def test_parse_map_header() -> None:
    header = parse_map_header(SAMPLE_HEADER)

    assert header.core_map_version == 907
    assert header.game_id == "euro2"
    assert header.game_id_raw == 0x0000000000750461
    assert header.game_map_version == 3


def test_parse_map_header_rejects_truncated_data() -> None:
    with pytest.raises(MapFormatError, match="requires 16 bytes"):
        parse_map_header(SAMPLE_HEADER[:15])


def test_decode_token_rejects_more_than_12_characters() -> None:
    with pytest.raises(MapFormatError, match="12-character limit"):
        decode_token(38**12)


def test_read_map_header_reads_only_header(tmp_path: Path) -> None:
    sample = tmp_path / "sample.base"
    sample.write_bytes(SAMPLE_HEADER + b"\x00" * 1024)

    header = read_map_header(sample)

    assert header.game_id == "euro2"
    assert header.core_map_version == 907
