from pathlib import Path

import pytest

from ets2_maplab.inspect import inspect_file


def test_inspect_file_reports_size_and_preview(tmp_path: Path) -> None:
    sample = tmp_path / "sample.base"
    sample.write_bytes(b"SCS\x00MAP")
    result = inspect_file(sample, preview_bytes=4)
    assert "Size: 7 bytes" in result
    assert "53 43 53 00" in result
    assert "ASCII: SCS." in result


def test_inspect_file_rejects_missing_path(tmp_path: Path) -> None:
    with pytest.raises(FileNotFoundError):
        inspect_file(tmp_path / "missing.data")


def test_inspect_file_rejects_negative_preview(tmp_path: Path) -> None:
    sample = tmp_path / "sample.data"
    sample.write_bytes(b"data")
    with pytest.raises(ValueError, match="preview_bytes"):
        inspect_file(sample, preview_bytes=-1)
