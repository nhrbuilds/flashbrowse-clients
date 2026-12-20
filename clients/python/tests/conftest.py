"""Fixtures shared by the suite: an isolated environment and the native binary."""

from __future__ import annotations

import os
import shutil
import sys
from pathlib import Path
from typing import Dict

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))


@pytest.fixture(autouse=True)
def the_mcp_sdk_is_present() -> None:
    """Fail every test when the SDK is missing, rather than skipping the half that uses it."""
    from flashbrowse import _mcp

    if not _mcp.MCP_AVAILABLE:
        pytest.fail(
            "the MCP SDK is required for the whole suite and could not be imported: "
            f"{_mcp.IMPORT_ERROR!r}. Install with `pip install -e '.[dev]'` on Python 3.10 or newer.",
            pytrace=False,
        )


@pytest.fixture()
def isolated_env(tmp_path: Path) -> Dict[str, str]:
    """An environment with its own cache and home, and nothing else from this machine."""
    home = tmp_path / "home"
    cache = tmp_path / "cache"
    scratch = tmp_path / "tmp"
    for directory in (home, cache, scratch):
        directory.mkdir()
    return {
        "PATH": os.environ.get("PATH", "/usr/bin:/bin"),
        "HOME": str(home),
        "XDG_CACHE_HOME": str(cache),
        "TMPDIR": str(scratch),
    }


@pytest.fixture()
def real_binary() -> str:
    """The native binary, for the integration cases.

    Without one these cases skip, except when FLASHBROWSE_REQUIRE_TEST_DEPS=1,
    which turns the skip into a failure. CI and any release check set it, so a
    green run can never be a run that quietly left the real binary unused.
    """
    candidate = os.environ.get("FLASHBROWSE_TEST_BINARY")
    if candidate and Path(candidate).is_file():
        return candidate
    found = shutil.which("flashbrowse")
    if found:
        return found
    message = "no flashbrowse binary available (set FLASHBROWSE_TEST_BINARY)"
    if os.environ.get("FLASHBROWSE_REQUIRE_TEST_DEPS") == "1":
        pytest.fail(message, pytrace=False)
    pytest.skip(message)


@pytest.fixture()
def recorder(tmp_path: Path) -> Path:
    """The file the fake binary appends each invocation to."""
    return tmp_path / "records.jsonl"
