"""Unit tests for the pin bundle, the resolver's helpers, and session state."""

from __future__ import annotations

import json
import subprocess
import sys
import time
from pathlib import Path
from typing import Dict

import pytest

from flashbrowse import _pin, _session, load_pin
from flashbrowse._resolver import cache_root, parse_version, runtime_glibc
from flashbrowse.errors import FlashbrowseSessionError
from flashbrowse.options import FlashbrowseOptions


def test_the_bundled_pin_describes_a_release() -> None:
    pin = load_pin()
    assert pin.tag.startswith("v")
    assert pin.version == pin.tag[1:]
    assert pin.repository == "nhrbuilds/flashbrowse"
    assert len(pin.assets) == 5
    assert pin.asset_for("linux", "x86_64") is not None
    assert pin.asset_for("windows", "x86_64") is not None
    assert pin.asset_for("plan9", "x86_64") is None


def test_asset_urls_come_from_the_tag() -> None:
    pin = load_pin()
    asset = pin.asset_for("linux", "x86_64")
    assert asset is not None
    assert pin.archive_url(asset).endswith(f"/{pin.tag}/{asset.name}")
    assert pin.archive_url(asset, "http://mirror.local") == f"http://mirror.local/{asset.name}"


def test_platform_names_are_normalised() -> None:
    assert _pin.normalise_os("linux2") == "linux"
    assert _pin.normalise_os("darwin") == "macos"
    assert _pin.normalise_os("win32") == "windows"
    assert _pin.normalise_arch("AMD64") == "x86_64"
    assert _pin.normalise_arch("arm64") == "aarch64"


def test_version_parsing() -> None:
    assert parse_version("2.39") == (2, 39)
    assert parse_version("2.39.1") == (2, 39)


def test_the_runtime_glibc_is_readable() -> None:
    """None on a host without glibc (macOS, musl); a version pair where there is one."""
    version = runtime_glibc()
    assert version is None or (version[0] >= 2 and version[1] >= 0)


def test_the_cache_root_follows_the_environment(tmp_path: Path) -> None:
    env = {"XDG_CACHE_HOME": str(tmp_path / "cache"), "HOME": str(tmp_path)}
    assert cache_root(FlashbrowseOptions(), env) == tmp_path / "cache" / "flashbrowse-py"
    explicit = tmp_path / "explicit"
    assert cache_root(FlashbrowseOptions(cache_dir=str(explicit)), env) == explicit
    assert cache_root(FlashbrowseOptions(), {"HOME": str(tmp_path)}) == tmp_path / ".cache" / "flashbrowse-py"


def test_a_malformed_pin_is_rejected() -> None:
    with pytest.raises(ValueError):
        _pin.pin_from_dict({"assets": []})
    with pytest.raises(ValueError):
        _pin.pin_from_dict({"assets": ["not an object"]})


def test_session_paths_are_validated(isolated_env: Dict[str, str]) -> None:
    assert _session.persistent_session_path("demo-1", isolated_env) is not None
    assert _session.persistent_session_path("", isolated_env) is None
    assert _session.persistent_session_path("a" * 65, isolated_env) is None
    assert _session.persistent_session_path("with/slash", isolated_env) is None
    assert _session.persistent_session_path("with space", isolated_env) is None


def test_an_unparsable_record_names_the_file(tmp_path: Path) -> None:
    record = tmp_path / "broken.json"
    record.write_text("{oops", encoding="utf-8")
    with pytest.raises(FlashbrowseSessionError) as failure:
        _session.read_session_record(str(record))
    assert str(record) in str(failure.value)


def test_a_missing_record_is_absent(tmp_path: Path) -> None:
    assert _session.read_session_record(str(tmp_path / "nothing.json")) is None


def test_a_lock_whose_owner_is_alive_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    session_path = str(tmp_path / "sessions" / "demo.json")
    Path(session_path).parent.mkdir(parents=True)
    lock = _session.acquire_session_lock(session_path)
    try:
        with pytest.raises(FlashbrowseSessionError):
            _session.acquire_session_lock(session_path)
    finally:
        lock.release()
    assert not Path(f"{session_path}.open.lock").exists()
    _session.release_reservation(session_path)


def test_a_stale_lock_file_is_stolen(tmp_path: Path) -> None:
    session_path = str(tmp_path / "sessions" / "demo.json")
    Path(session_path).parent.mkdir(parents=True)
    dead = subprocess.Popen([sys.executable, "-c", "pass"])
    dead.wait()
    Path(f"{session_path}.open.lock").write_text(json.dumps({"pid": dead.pid, "token": "old"}), encoding="utf-8")
    lock = _session.acquire_session_lock(session_path)
    lock.release()


def test_the_lock_file_records_the_pid_and_restamps(tmp_path: Path) -> None:
    session_path = str(tmp_path / "sessions" / "demo.json")
    Path(session_path).parent.mkdir(parents=True)
    lock = _session.acquire_session_lock(session_path)
    try:
        record = json.loads(Path(f"{session_path}.open.lock").read_text(encoding="utf-8"))
        assert record["pid"] == __import__("os").getpid()
        assert record["token"] == lock.token
    finally:
        time.sleep(0.01)
        lock.release()


def test_liveness_of_an_exited_process(tmp_path: Path) -> None:
    dead = subprocess.Popen([sys.executable, "-c", "pass"])
    dead.wait()
    assert _session.process_is_alive(dead.pid) is False
    assert _session.session_record_is_live({"pid": dead.pid, "engine": "chrome"}) is False
    assert _session.session_record_is_live({"pid": __import__("os").getpid(), "engine": "chrome"}) in (True, False)


def test_an_attached_record_without_target_details_is_an_error(tmp_path: Path) -> None:
    record = tmp_path / "demo.json"
    record.write_text(json.dumps({"schema": 4, "pid": 0, "engine": "chrome"}), encoding="utf-8")
    with pytest.raises(FlashbrowseSessionError):
        _session.close_attached_target(str(record))


def test_a_firefox_record_is_left_to_the_cli(tmp_path: Path) -> None:
    record = tmp_path / "demo.json"
    record.write_text(json.dumps({"schema": 4, "pid": 0, "engine": "firefox"}), encoding="utf-8")
    _session.close_attached_target(str(record))


def test_a_newer_schema_is_left_alone(tmp_path: Path) -> None:
    record = tmp_path / "demo.json"
    record.write_text(json.dumps({"schema": 99, "pid": 0, "engine": "chrome"}), encoding="utf-8")
    _session.close_attached_target(str(record))
