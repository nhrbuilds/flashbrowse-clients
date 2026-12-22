"""Fault injection: what the client does when the binary, the archive, or the server misbehaves.

Every case here is a failure the client must survive with a specific typed
reaction. The executable is a fake that misbehaves on demand, so each case runs
in milliseconds and no browser is involved.
"""

from __future__ import annotations

import os
import sys
import time
from pathlib import Path
from typing import Any, Dict, List

import pytest

from flashbrowse import (
    Flashbrowse,
    FlashbrowseBinaryError,
    FlashbrowseError,
    FlashbrowseMcpError,
    FlashbrowseMcpTimeoutError,
    FlashbrowseOptions,
    FlashbrowseOutputLimitError,
    FlashbrowseTimeoutError,
    FlashbrowseVerificationError,
    McpClientOptions,
    RunOptions,
    native_pin,
)
from flashbrowse._resolver import BinaryResolver
from flashbrowse.mcp_client import SyncMCPClient
from support import (
    FIXTURES,
    alive,
    fake_client,
    make_pin,
    pin_for_archive,
    records,
    serve_directory,
    tarball,
    write_script,
)

# -- the executable -------------------------------------------------------------


def test_a_missing_executable_is_reported(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    missing = tmp_path / "does-not-exist" / "flashbrowse"
    client = Flashbrowse(FlashbrowseOptions(binary_path=str(missing), env=dict(isolated_env)))
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["--version"])
    assert "flashbrowse" in str(failure.value)
    assert failure.value.exit_code is None


def test_a_non_executable_file_is_reported(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    blocked = tmp_path / "flashbrowse"
    blocked.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
    blocked.chmod(0o644)
    client = Flashbrowse(FlashbrowseOptions(binary_path=str(blocked), env=dict(isolated_env)))
    with pytest.raises(FlashbrowseError):
        client.run(["--version"])


def test_a_binary_reporting_another_version_is_not_silently_trusted(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="version-wrong"))
    assert client.run(["--version"]) == "flashbrowse 9.9.9\n"
    assert client.native_version == native_pin()["version"], (
        "the pinned version must come from the pin, never from whatever the binary prints"
    )


@pytest.mark.parametrize("code", [1, 2, 64, 126, 127, 130, 137])
def test_an_exit_code_reaches_the_error(
    tmp_path: Path, isolated_env: Dict[str, str], code: int
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="exit", FAKE_EXIT_CODE=str(code)))
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["--version"])
    assert failure.value.exit_code == code
    assert str(code) in str(failure.value)


def test_a_failure_without_stderr_does_not_dangle(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="fail-empty"))
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["--version"])
    assert str(failure.value) == "flashbrowse exited with code 3"
    assert failure.value.stderr == ""


def test_a_process_killed_by_a_signal_reports_the_signal(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="signal"))
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["--version"])
    assert failure.value.signal is not None and failure.value.signal > 0
    assert failure.value.exit_code is None
    assert "signal" in str(failure.value)


def test_a_process_that_ignores_sigterm_is_killed(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="ignore-term", FAKE_RECORD=str(recorder)))
    started = time.time()
    with pytest.raises(FlashbrowseTimeoutError):
        client.run(["--version"], RunOptions(timeout=0.5))
    elapsed = time.time() - started
    assert elapsed < 15, f"the escalation took {elapsed:.1f}s"
    pid = int(records(recorder)[0]["pid"])
    time.sleep(0.2)
    assert not alive(pid), "the child survived the kill escalation"


def test_a_single_oversized_line_does_not_fill_memory(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="long-line", FAKE_BYTES="4000000"))
    with pytest.raises(FlashbrowseOutputLimitError):
        client.run(["--version"], RunOptions(max_output_bytes=8192))


def test_an_output_limit_is_reported_even_with_no_timeout_set(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    """A child that refuses SIGTERM must still end at the output limit.

    With no timeout configured, the only thing that can stop the child is the
    output limit itself, so it escalates to SIGKILL instead of sending one
    SIGTERM and waiting forever.
    """
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="ignore-term-flood"))
    started = time.monotonic()
    with pytest.raises(FlashbrowseOutputLimitError) as failure:
        client.run(["--version"], RunOptions(max_output_bytes=8192))
    elapsed = time.monotonic() - started
    assert elapsed < 15, f"the escalation took {elapsed:.1f}s"
    assert "output limit" in str(failure.value)


def test_an_output_limit_is_reported_before_a_generous_timeout(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="ignore-term-flood"))
    started = time.monotonic()
    with pytest.raises(FlashbrowseOutputLimitError):
        client.run(["--version"], RunOptions(timeout=60.0, max_output_bytes=8192))
    assert time.monotonic() - started < 15


def test_a_timed_out_command_takes_its_descendants_with_it(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    """A timed-out command must not leave a browser of its own behind."""
    script = write_script(tmp_path / "bin", "flashbrowse")
    record = tmp_path / "child.pid"
    client = fake_client(
        script, dict(isolated_env, FAKE_MODE="spawn-child", FAKE_CHILD_RECORD=str(record))
    )
    with pytest.raises(FlashbrowseTimeoutError):
        client.run(["--version"], RunOptions(timeout=0.5))
    assert record.exists(), "the fake command never started its descendant"
    child = int(record.read_text(encoding="utf-8"))
    deadline = time.monotonic() + 5.0
    while alive(child) and time.monotonic() < deadline:
        time.sleep(0.05)
    assert not alive(child), "the descendant survived the timeout"


def test_an_output_limit_takes_descendants_with_it_too(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    record = tmp_path / "child.pid"
    client = fake_client(
        script,
        dict(isolated_env, FAKE_MODE="spawn-child", FAKE_CHILD_RECORD=str(record), FAKE_FLOOD="1"),
    )
    with pytest.raises(FlashbrowseOutputLimitError):
        client.run(["--version"], RunOptions(max_output_bytes=8192))
    child = int(record.read_text(encoding="utf-8"))
    deadline = time.monotonic() + 5.0
    while alive(child) and time.monotonic() < deadline:
        time.sleep(0.05)
    assert not alive(child), "the descendant survived the output limit"


def test_a_stderr_flood_keeps_only_a_tail(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    script = write_script(tmp_path / "bin", "flashbrowse")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="stderr-flood", FAKE_STDERR_LINES="2000"))
    output = client.run(["--version"])
    assert output == "the real output\n"
    # A flood on stderr must not disturb stdout, and a failure that follows it
    # must carry a bounded excerpt rather than the whole flood.
    failing = fake_client(script, dict(isolated_env, FAKE_MODE="exit", FAKE_EXIT_CODE="2"))
    with pytest.raises(FlashbrowseError) as failure:
        failing.run(["--version"])
    assert len(failure.value.stderr) <= 4100


def test_an_unwritable_cache_is_a_typed_error(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    """A `cache_dir` that is a file must not surface as a bare `OSError`."""
    blocked = tmp_path / "cache-is-a-file"
    blocked.write_text("", encoding="utf-8")
    pin = pin_for_archive(tarball())
    resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), cache_dir=str(blocked)))
    resolver.pin = pin
    with pytest.raises(FlashbrowseBinaryError) as failure:
        resolver.install_bytes(pin.assets[0], b"contents")
    assert "cache" in str(failure.value)
    assert "cache_dir" in str(failure.value)


def test_a_drip_feed_download_hits_its_overall_deadline(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    """`download_timeout` is a deadline, not just a per-read socket timeout."""
    import threading
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

    archive = tarball(payload=os.urandom(40_000))
    pin = pin_for_archive(archive)

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self) -> None:  # noqa: N802 - the server names it
            self.send_response(200)
            self.send_header("content-length", str(len(archive)))
            self.end_headers()
            for offset in range(0, len(archive), 1024):
                try:
                    self.wfile.write(archive[offset : offset + 1024])
                    self.wfile.flush()
                except OSError:
                    return
                time.sleep(0.1)

        def log_message(self, *args: Any) -> None:
            pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        url = f"http://127.0.0.1:{server.server_address[1]}"
        resolver = BinaryResolver(
            FlashbrowseOptions(env=dict(isolated_env), download_base_url=url, download_timeout=0.4)
        )
        resolver.pin = pin
        began = time.monotonic()
        with pytest.raises(FlashbrowseBinaryError) as failure:
            resolver.install()
        elapsed = time.monotonic() - began
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)
    assert "did not finish" in str(failure.value), str(failure.value)
    assert elapsed < 8, f"the deadline took {elapsed:.1f}s to fire"


def test_a_host_without_glibc_is_told_the_linux_archive_needs_it(
    tmp_path: Path, isolated_env: Dict[str, str], monkeypatch: pytest.MonkeyPatch
) -> None:
    """A musl host is published for; it is not told the platform is unsupported."""
    import platform as platform_module

    from flashbrowse import _resolver

    monkeypatch.setattr(_resolver, "runtime_glibc", lambda: None)
    monkeypatch.setattr(_resolver._pin, "normalise_os", lambda: "linux")
    monkeypatch.setattr(_resolver._pin, "normalise_arch", lambda: "x86_64")
    resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), cache_dir=str(tmp_path / "cache")))
    resolver.pin = pin_for_archive(tarball())
    with pytest.raises(FlashbrowseBinaryError) as failure:
        resolver.install()
    message = str(failure.value)
    assert "glibc" in message
    assert "publishes no archive" not in message
    assert platform_module.system() == "Linux"


# -- the archive ---------------------------------------------------------------


def _served(tmp_path: Path, pin_source: bytes, archive: bytes) -> tuple:
    """A pin built from `pin_source`, serving `archive` instead."""
    pin = make_pin(pin_source)
    served = tmp_path / "served"
    served.mkdir()
    (served / pin.assets[0].name).write_bytes(archive)
    return pin, served


def test_an_archive_with_a_flipped_byte_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    good = tarball()
    archive = bytearray(good)
    archive[100] = (archive[100] + 7) % 256
    pin, served = _served(tmp_path, good, bytes(archive))
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError):
            resolver.install()


def test_a_short_archive_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    good = tarball()
    pin, served = _served(tmp_path, good, good[: len(good) // 2])
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError) as failure:
            resolver.install()
    assert pin.assets[0].name in str(failure.value)


def test_a_long_archive_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    good = tarball()
    pin, served = _served(tmp_path, good, good + b"trailing bytes")
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError):
            resolver.install()


def test_an_archive_without_the_executable_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    archive = tarball(executable_name="not-the-binary")
    pin = pin_for_archive(archive)
    served = tmp_path / "served"
    served.mkdir()
    (served / pin.assets[0].name).write_bytes(archive)
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError) as failure:
            resolver.install()
    assert "flashbrowse" in str(failure.value)


def test_a_corrupt_gzip_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    garbage = b"\x1f\x8b" + b"\x00" * 40
    pin = pin_for_archive(garbage)
    served = tmp_path / "served"
    served.mkdir()
    (served / pin.assets[0].name).write_bytes(garbage)
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError) as failure:
            resolver.install()
    assert "could not be read" in str(failure.value)


def test_a_missing_asset_is_a_404_not_a_hang(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    empty = tmp_path / "empty"
    empty.mkdir()
    with serve_directory(empty) as url:
        resolver = BinaryResolver(
            FlashbrowseOptions(env=dict(isolated_env), download_base_url=url, download_timeout=5.0)
        )
        with pytest.raises(FlashbrowseBinaryError) as failure:
            resolver.install()
    assert "404" in str(failure.value)


def test_an_unreachable_download_is_reported(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    resolver = BinaryResolver(
        FlashbrowseOptions(env=dict(isolated_env), download_base_url="http://127.0.0.1:1", download_timeout=2.0)
    )
    with pytest.raises(FlashbrowseBinaryError):
        resolver.install()


def test_an_installed_binary_from_a_good_archive_runs(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    """The positive control: the same path succeeds when nothing is corrupted."""
    payload = f"#!{sys.executable}\nprint('installed ok')\n".encode("utf-8")
    archive = tarball(payload=payload)
    pin, served = _served(tmp_path, archive, archive)
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        installed = resolver.install()
    assert installed.is_file() and os.access(installed, os.X_OK)
    assert installed.read_bytes() == payload


# -- the MCP server ------------------------------------------------------------


def raw_client(mode: str, **options: Any) -> SyncMCPClient:
    return SyncMCPClient(
        sys.executable,
        [str(FIXTURES / "raw_mcp_server.py")],
        env=dict(os.environ, FAKE_RAW_MODE=mode),
        options=McpClientOptions(request_timeout=1.0, initialize_timeout=5.0, shutdown_timeout=2.0, **options),
    )


FAULTS: List[str] = [
    "invalid-json",
    "unknown-id",
    "duplicate-id",
    "no-id",
    "partial",
    "crlf",
    "empty-line",
    "long-line",
    "notify",
    "close-mid",
    "exit-mid",
    "error-500",
]


@pytest.mark.parametrize("mode", FAULTS)
def test_a_misbehaving_server_never_leaves_a_hanging_request(mode: str) -> None:
    """Every fault ends in a result or an error within the request budget."""
    client = raw_client(mode)
    started = time.time()
    outcome: Any = None
    try:
        client.start()
        try:
            outcome = client.list_tools()
        finally:
            client.close()
    except FlashbrowseMcpError as error:
        outcome = error
    elapsed = time.time() - started
    assert elapsed < 10, f"{mode} took {elapsed:.1f}s"
    assert outcome is not None
    if isinstance(outcome, FlashbrowseMcpError):
        assert str(outcome), f"{mode} produced an error with no message"


def test_invalid_json_is_reported_as_such() -> None:
    client = raw_client("invalid-json")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "invalid JSON" in str(failure.value)


def test_a_message_that_is_not_json_rpc_is_reported_as_such() -> None:
    client = raw_client("no-id")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "not a JSON-RPC message" in str(failure.value)


def test_an_empty_line_is_a_framing_error() -> None:
    client = raw_client("empty-line")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "empty protocol line" in str(failure.value)


def test_a_response_with_an_unknown_id_does_not_resolve_anything() -> None:
    client = raw_client("unknown-id")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpTimeoutError):
            client.list_tools()
    finally:
        client.close()


def test_a_duplicate_response_leaves_the_connection_usable() -> None:
    client = raw_client("duplicate-id")
    try:
        client.start()
        assert client.list_tools() is not None
        assert client.list_tools() is not None
    finally:
        client.close()


def test_a_partial_line_is_reassembled() -> None:
    client = raw_client("partial")
    try:
        client.start()
        assert client.list_tools().tools is not None
    finally:
        client.close()


def test_crlf_terminators_are_accepted() -> None:
    client = raw_client("crlf")
    try:
        client.start()
        assert client.list_tools().tools is not None
    finally:
        client.close()


def test_a_line_past_the_limit_is_refused() -> None:
    client = raw_client("long-line", max_line_bytes=4096, max_response_line_bytes=4096)
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "4096" in str(failure.value)


def test_a_server_notification_does_not_disturb_the_request() -> None:
    client = raw_client("notify")
    try:
        client.start()
        assert client.list_tools() is not None
    finally:
        client.close()


def test_a_server_that_closes_mid_response_is_reported() -> None:
    client = raw_client("close-mid")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "incomplete" in str(failure.value) or "closed" in str(failure.value).lower()


def test_a_server_that_exits_mid_request_is_reported() -> None:
    client = raw_client("exit-mid")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert "closed" in str(failure.value).lower()


def test_a_json_rpc_error_carries_its_data() -> None:
    client = raw_client("error-500")
    try:
        client.start()
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.list_tools()
    finally:
        client.close()
    assert failure.value.code == -32000
    assert failure.value.data == {"why": "because"}
    assert str(failure.value) == "server exploded"
