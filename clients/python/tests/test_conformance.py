"""The conformance contract from spec/conformance.json, case by case.

Each test below is one case of the contract; `test_the_contract_is_fully_implemented`
fails when a case has no implementation here, so the spec and the suite cannot
drift apart. Cases that need a native binary are marked `integration` and skip
without one, exactly as the contract's `requires` field says.
"""

from __future__ import annotations

import json
import os
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Dict, Iterator

import pytest

from flashbrowse import (
    ActOptions,
    CloseOptions,
    Flashbrowse,
    FlashbrowseBinaryError,
    FlashbrowseError,
    FlashbrowseMcpError,
    FlashbrowseMcpTimeoutError,
    FlashbrowseOptions,
    FlashbrowseOutputLimitError,
    FlashbrowseSessionError,
    FlashbrowseTimeoutError,
    FlashbrowseVerificationError,
    McpClientOptions,
    OpenOptions,
    _pin,
    _session,
)
from flashbrowse._resolver import BinaryResolver
from flashbrowse.mcp_client import SyncMCPClient
from support import (
    FIXTURES,
    alive,
    fake_client,
    last_argv,
    make_pin,
    records,
    serve_directory,
    sha256,
    tarball,
    write_script,
)

REPO_ROOT = Path(__file__).resolve().parents[3]
SPEC_DIR = REPO_ROOT / "spec"


@pytest.fixture()
def client(real_binary: str, isolated_env: Dict[str, str]) -> Flashbrowse:
    """The real client the cases that need one share."""
    return Flashbrowse(FlashbrowseOptions(binary_path=real_binary, env=isolated_env))


@pytest.fixture()
def fake(recorder: Path, isolated_env: Dict[str, str]) -> Iterator[Flashbrowse]:
    script = write_script(Path(isolated_env["HOME"]).parent / "bin")
    env = dict(isolated_env, FAKE_RECORD=str(recorder))
    yield fake_client(script, env)


@pytest.fixture()
def recorder(tmp_path: Path) -> Path:
    return tmp_path / "records.jsonl"


# -- C01..C10: binary resolution ------------------------------------------------


def test_c01_configured_executable_wins(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    chosen = write_script(tmp_path / "chosen")
    competitor = write_script(tmp_path / "competitor")
    env = dict(isolated_env, FAKE_RECORD=str(recorder), PATH=f"{competitor.parent}{os.pathsep}{isolated_env['PATH']}")
    client = fake_client(chosen, env)
    assert client.run(["--version"]) == '["--version"]'
    assert records(recorder)[0]["argv"] == ["--version"]


def test_c02_environment_variable_is_the_fallback(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    first = write_script(tmp_path / "first")
    second = write_script(tmp_path / "second", "flashbrowse-second")
    env = dict(isolated_env, FLASHBROWSE_BIN=str(first), FAKE_RECORD=str(recorder))
    Flashbrowse(FlashbrowseOptions(env=env)).run(["--version"])
    assert records(recorder)[0]["argv"] == ["--version"]

    explicit = fake_client(second, env)
    explicit.run(["--version"])
    assert len(records(recorder)) == 2
    _ = first


def test_c03_path_is_searched_and_non_executables_are_skipped(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    directory = tmp_path / "path-dir"
    directory.mkdir()
    blocked = directory / "flashbrowse"
    blocked.write_text("#!/bin/sh\nexit 1\n", encoding="utf-8")
    blocked.chmod(0o644)
    executable = write_script(directory)
    env = dict(isolated_env, PATH=f"{tmp_path}{os.pathsep}{directory}")
    resolver = BinaryResolver(FlashbrowseOptions(env=env))
    assert resolver.resolve() == str(executable.resolve())


def test_c04_a_javascript_shim_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    directory = tmp_path / "shim-dir"
    directory.mkdir()
    shim = directory / "flashbrowse"
    shim.write_text("#!/usr/bin/env node\nconsole.log('shim')\n", encoding="utf-8")
    shim.chmod(0o755)
    env = dict(isolated_env, PATH=str(directory))
    resolver = BinaryResolver(FlashbrowseOptions(env=env))
    with pytest.raises(FlashbrowseBinaryError) as failure:
        resolver.resolve()
    message = str(failure.value)
    assert "shim" in message
    assert "FLASHBROWSE_BIN" in message


def test_c05_a_verified_cache_is_reused_without_download(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    pin = make_pin(tarball())
    asset = pin.assets[0]
    target_dir = Path(isolated_env["XDG_CACHE_HOME"]) / "flashbrowse-py" / pin.tag / f"{asset.os_name}-{asset.arch}"
    target_dir.mkdir(parents=True)
    script = write_script(target_dir)
    env = dict(isolated_env, FAKE_RECORD=str(recorder))
    client = Flashbrowse(FlashbrowseOptions(env=env, download_base_url="http://127.0.0.1:1", download_timeout=1.0))
    client.resolver.pin = _pin_with_digest(pin, sha256(script.read_bytes()))
    assert client.run(["--version"]) == '["--version"]'
    assert records(recorder)[0]["argv"] == ["--version"]


def _pin_with_digest(pin: "_pin.NativePin", digest: str) -> "_pin.NativePin":
    asset = pin.assets[0]
    replacement = _pin.NativeAsset(
        name=asset.name,
        os_name=asset.os_name,
        arch=asset.arch,
        archive_format=asset.archive_format,
        executable=asset.executable,
        size=asset.size,
        sha256=asset.sha256,
        binary_sha256=digest,
        min_glibc=asset.min_glibc,
    )
    return _pin.NativePin(
        schema=pin.schema,
        repository=pin.repository,
        tag=pin.tag,
        version=pin.version,
        commit=pin.commit,
        release_url=pin.release_url,
        assets=[replacement],
    )


def test_c06_a_corrupted_cache_is_replaced(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    payload = b"#!/bin/sh\necho replaced\n"
    archive = tarball(payload=payload)
    pin = make_pin(archive)
    asset = pin.assets[0]
    base = Path(isolated_env["XDG_CACHE_HOME"]) / "flashbrowse-py" / pin.tag / f"{asset.os_name}-{asset.arch}"
    base.mkdir(parents=True)
    (base / "flashbrowse").write_bytes(b"#!/bin/sh\necho tampered\n")
    served = tmp_path / "served"
    served.mkdir()
    (served / asset.name).write_bytes(archive)
    env = dict(isolated_env, FAKE_RECORD=str(recorder))
    with serve_directory(served) as url:
        client = Flashbrowse(FlashbrowseOptions(env=env, download_base_url=url))
        client.resolver.pin = pin
        resolver = client.resolver
        resolved = resolver.resolve()
    assert Path(resolved).read_bytes() == payload
    assert resolver.file_sha256(Path(resolved)) == asset.binary_sha256


def test_c07_an_archive_with_the_wrong_digest_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    archive = tarball()
    pin = make_pin(archive)
    corrupted = bytearray(archive)
    corrupted[-1] = (corrupted[-1] + 1) % 256
    served = tmp_path / "served"
    served.mkdir()
    (served / pin.assets[0].name).write_bytes(bytes(corrupted))
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError):
            resolver.install()
    root = Path(isolated_env["XDG_CACHE_HOME"]) / "flashbrowse-py"
    if root.exists():
        assert not list(root.rglob("flashbrowse"))


def test_c08_an_archive_of_the_wrong_length_is_refused(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    archive = tarball()
    pin = make_pin(archive)
    served = tmp_path / "served"
    served.mkdir()
    (served / pin.assets[0].name).write_bytes(archive[:-10])
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError):
            resolver.install()
    root = Path(isolated_env["XDG_CACHE_HOME"]) / "flashbrowse-py"
    assert not root.exists() or not list(root.rglob("flashbrowse"))


def test_c09_an_unsupported_platform_is_named(isolated_env: Dict[str, str], monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(_pin, "normalise_os", lambda value=None: "solaris")
    monkeypatch.setattr(_pin, "normalise_arch", lambda value=None: "sparc")
    resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env)))
    with pytest.raises(FlashbrowseBinaryError) as failure:
        resolver.install()
    assert "solaris" in str(failure.value) and "sparc" in str(failure.value)


def test_c10_an_old_glibc_is_refused(
    isolated_env: Dict[str, str], monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    from flashbrowse import _resolver

    monkeypatch.setattr(_resolver, "runtime_glibc", lambda: (2, 17))
    monkeypatch.setattr(_pin, "normalise_os", lambda value=None: "linux")
    archive = tarball()
    pin = make_pin(archive, min_glibc="2.39")
    monkeypatch.setattr(_pin, "load_pin", lambda: pin)
    resolver = BinaryResolver(FlashbrowseOptions(env=dict(isolated_env), download_base_url="http://127.0.0.1:1"))
    with pytest.raises(FlashbrowseBinaryError) as failure:
        resolver.install()
    assert "2.39" in str(failure.value) and "2.17" in str(failure.value)


# -- C11..C17: the process layer ------------------------------------------------


def test_c11_stdout_is_returned_untouched(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FAKE_MODE="raw")
    assert fake_client(script, env).run(["--version"]) == "flashbrowse 1.13.0 \n\n"


def test_c12_a_failing_command_reports_its_exit_code(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_MODE="fail"))
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["--version"])
    error = failure.value
    assert error.exit_code == 3
    assert "boom" in error.stderr
    assert error.command == ("--version",)


def test_c13_output_past_the_limit_stops_the_child(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    from flashbrowse import RunOptions

    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FAKE_MODE="flood", FAKE_BYTES=str(8 * 1024 * 1024), FAKE_RECORD=str(recorder))
    started = time.time()
    with pytest.raises(FlashbrowseOutputLimitError):
        fake_client(script, env).run(["--version"], RunOptions(max_output_bytes=4096))
    assert time.time() - started < 20


def test_c14_a_timeout_ends_the_process(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    from flashbrowse import RunOptions

    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FAKE_MODE="hang", FAKE_RECORD=str(recorder))
    with pytest.raises(FlashbrowseTimeoutError):
        fake_client(script, env).run(["--version"], RunOptions(timeout=0.5))
    pid = records(recorder)[0]["pid"]
    time.sleep(0.2)
    assert not alive(int(pid))


def test_c15_global_flags_come_before_the_command(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FAKE_RECORD=str(recorder))
    client = fake_client(script, env, engine="firefox")
    client.run(["open", "example.com"])
    assert last_argv(recorder)[:3] == ["--engine", "firefox", "open"]


def test_c16_values_that_read_as_flags_are_joined(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    client.open("example.com", OpenOptions(out="", section="-odd"))
    argv = last_argv(recorder)
    assert "--out=" in argv
    assert "--section=-odd" in argv


def test_c17_optional_booleans_are_explicit(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FAKE_RECORD=str(recorder))
    fake_client(script, env, no_sandbox=True, allow_file=False).run(["--version"])
    assert {"--no-sandbox=true", "--allow-file=false"} <= set(last_argv(recorder))
    fake_client(script, env).run(["--version"])
    assert not {"--no-sandbox", "--allow-file"} & set(last_argv(recorder))


# -- C18..C21: the typed surface ------------------------------------------------


def test_c18_open_renders_its_arguments_in_order(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    client.open(
        "example.com",
        OpenOptions(
            session_id="demo",
            cdp_url="ws://127.0.0.1:9222/devtools/browser/x",
            bidi_url="ws://127.0.0.1:9223",
            user_data_dir="/tmp/profile",
            geometry=True,
            max_depth=3,
            target=5,
            out="/tmp/tree.txt",
            auto_outline_tokens=100,
            section="s2",
            outline=True,
        ),
    )
    assert last_argv(recorder) == [
        "open",
        "example.com",
        "--session-id",
        "demo",
        "--cdp-url",
        "ws://127.0.0.1:9222/devtools/browser/x",
        "--bidi-url",
        "ws://127.0.0.1:9223",
        "--user-data-dir",
        "/tmp/profile",
        "--geometry",
        "--max-depth",
        "3",
        "--target",
        "5",
        "--out",
        "/tmp/tree.txt",
        "--auto-outline-tokens",
        "100",
        "--section",
        "s2",
        "--outline",
    ]


def test_c19_act_takes_the_action_id_positionally(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    client.act(
        7,
        ActOptions(session_id="demo", action="fill", value="text", auto_outline_tokens=100, section="s2", outline=True),
    )
    assert last_argv(recorder) == [
        "act",
        "7",
        "--session-id",
        "demo",
        "--action",
        "fill",
        "--value",
        "text",
        "--auto-outline-tokens",
        "100",
        "--section",
        "s2",
        "--outline",
    ]


def test_c20_update_only_checks(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    from flashbrowse import UpdateOptions

    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    with pytest.raises(FlashbrowseError):
        client.update()
    assert not records(recorder)
    client.update(UpdateOptions(check=True))
    assert last_argv(recorder) == ["update", "--check"]


def test_c21_an_invalid_choice_is_refused_before_spawn(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    script = write_script(tmp_path / "bin")
    offending = FlashbrowseOptions(binary_path=str(script), env=dict(isolated_env), engine="webkit")  # type: ignore[arg-type]
    with pytest.raises(ValueError) as failure:
        Flashbrowse(offending).run(["--version"])
    assert "chrome, chromium, firefox" in str(failure.value)
    assert not records(recorder)


# -- C22..C27: sessions ---------------------------------------------------------


def _sessions_dir(env: Dict[str, str]) -> Path:
    return Path(env["XDG_CACHE_HOME"]) / "flashbrowse" / "sessions"


def test_c22_an_unusable_session_id_is_passed_through(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    client.open("example.com", OpenOptions(session_id="not a session id"))
    argv = last_argv(recorder)
    assert argv[argv.index("--session-id") + 1] == "not a session id"
    assert not list(_sessions_dir(isolated_env).glob("*.open.lock"))


def test_c23_a_live_session_refuses_a_second_open(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    session_path = _session.persistent_session_path("demo", isolated_env)
    assert session_path is not None
    Path(session_path).parent.mkdir(parents=True, exist_ok=True)
    Path(session_path).write_text(json.dumps({"schema": 4, "engine": "chrome", "pid": 4242}), encoding="utf-8")
    monkeypatch.setattr(_session, "session_record_is_live", lambda record: True)
    with pytest.raises(FlashbrowseSessionError):
        client.open("example.com", OpenOptions(session_id="demo"))
    assert not records(recorder)


def test_c24_a_dead_process_lock_is_stolen(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    session_path = _session.persistent_session_path("demo", isolated_env)
    assert session_path is not None
    Path(session_path).parent.mkdir(parents=True, exist_ok=True)
    dead = subprocess.Popen([sys.executable, "-c", "pass"])
    dead.wait()
    Path(f"{session_path}.open.lock").write_text(json.dumps({"pid": dead.pid, "token": "stale"}), encoding="utf-8")
    client.open("example.com", OpenOptions(session_id="demo"))
    assert last_argv(recorder)[:2] == ["open", "example.com"]
    assert not Path(f"{session_path}.open.lock").exists()


def test_c25_an_unreadable_record_is_an_error(tmp_path: Path, isolated_env: Dict[str, str], recorder: Path) -> None:
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    session_path = _session.persistent_session_path("demo", isolated_env)
    assert session_path is not None
    Path(session_path).parent.mkdir(parents=True, exist_ok=True)
    Path(session_path).write_text("{not json", encoding="utf-8")
    with pytest.raises(FlashbrowseSessionError) as failure:
        client.open("example.com", OpenOptions(session_id="demo"))
    assert session_path in str(failure.value)
    assert not records(recorder)


def test_c26_close_removes_the_record_and_closes_an_attached_tab(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    import threading
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

    seen: list = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self) -> None:  # noqa: N802 - the server names it
            seen.append(self.path)
            self.send_response(200)
            self.send_header("content-length", "2")
            self.end_headers()
            self.wfile.write(b"ok")

        def log_message(self, *args: Any) -> None:
            pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        port = server.server_address[1]
        script = write_script(tmp_path / "bin")
        client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder), FAKE_DELETE_SESSION="1"))
        session_path = _session.persistent_session_path("demo", isolated_env)
        assert session_path is not None
        Path(session_path).parent.mkdir(parents=True, exist_ok=True)
        Path(session_path).write_text(
            json.dumps(
                {
                    "schema": 4,
                    "engine": "chrome",
                    "pid": 0,
                    "browser_ws_url": f"ws://127.0.0.1:{port}/devtools/browser/abc",
                    "target_id": "T1",
                }
            ),
            encoding="utf-8",
        )
        client.close(CloseOptions(session_id="demo"))
        assert seen == ["/json/close/T1"]
        assert last_argv(recorder) == ["close", "--session-id", "demo"]
        assert not Path(f"{session_path}.open.lock").exists()
        assert _session.reservation(session_path) is None
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)


def test_a_held_lock_on_close_does_not_wedge_the_id(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    """A refused close must leave the id usable, not `opening` forever."""
    script = write_script(tmp_path / "bin")
    client = fake_client(script, dict(isolated_env, FAKE_RECORD=str(recorder), FAKE_DELETE_SESSION="1"))
    session_path = _session.persistent_session_path("demo", isolated_env)
    assert session_path is not None
    Path(session_path).parent.mkdir(parents=True, exist_ok=True)
    holder = _session.acquire_session_lock(session_path)
    try:
        with pytest.raises(FlashbrowseSessionError):
            client.close(CloseOptions(session_id="demo"))
        assert _session.reservation(session_path) is None
        assert not records(recorder)
    finally:
        holder.release()
    client.close(CloseOptions(session_id="demo"))
    assert last_argv(recorder) == ["close", "--session-id", "demo"]
    assert _session.reservation(session_path) is None


def test_c27_records_live_where_the_cli_puts_them(isolated_env: Dict[str, str]) -> None:
    path = _session.persistent_session_path("demo", isolated_env)
    assert path == str((Path(isolated_env["XDG_CACHE_HOME"]) / "flashbrowse" / "sessions" / "demo.json").resolve())
    assert _session.persistent_session_path("bad id", isolated_env) is None


# -- C28..C35: MCP ---------------------------------------------------------------


@pytest.fixture()
def mcp_script() -> Path:
    return FIXTURES / "fake_mcp_server.py"


def _mcp(script: Path, env: Dict[str, str], **options: Any) -> SyncMCPClient:
    client = SyncMCPClient(sys.executable, [str(script)], env=env, options=McpClientOptions(**options))
    client.start()
    return client


def test_c28_initialize_negotiates_a_revision(mcp_script: Path) -> None:
    env = dict(os.environ)
    with _mcp(mcp_script, env) as client:
        result = client.initialize()
        assert result.protocol_version == "2025-06-18"
        assert client.negotiated_protocol_version == "2025-06-18"
        assert client.server_info is not None and client.server_info.name == "fake-flashbrowse"
    for version in ("2025-03-26", "2024-11-05"):
        with _mcp(mcp_script, dict(os.environ, FAKE_MCP_PROTOCOL=version)) as client:
            assert client.initialize().protocol_version == version


def test_c29_list_tools_follows_the_cursor(mcp_script: Path) -> None:
    with _mcp(mcp_script, dict(os.environ)) as client:
        tools = client.list_tools()
        assert {tool.name for tool in tools.tools} == {"echo", "slow", "fail", "isfailure", "big", "crash"}
        assert tools.tools[0].input_schema is not None
    with _mcp(mcp_script, dict(os.environ, FAKE_MCP_PAGE_TOOLS="1")) as client:
        paged = client.list_tools()
        assert len(paged.tools) == 6


def test_c30_call_tool_returns_results_including_failures(mcp_script: Path) -> None:
    with _mcp(mcp_script, dict(os.environ)) as client:
        echoed = client.call_tool("echo", {"text": "hi"})
        assert echoed.content[0].text == '{"text": "hi"}'
        failure = client.call_tool("isfailure")
        assert failure.is_error is True


def test_c31_a_json_rpc_error_carries_code_method_and_data(mcp_script: Path) -> None:
    with _mcp(mcp_script, dict(os.environ)) as client:
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.call_tool("fail")
        error = failure.value
        assert error.code == -32602
        assert error.method == "tools/call"
        assert error.data == {"tool": "fail", "reason": "deliberate"}
        assert "invalid params" in str(error)


def test_c32_a_request_timeout_raises_the_mcp_timeout(mcp_script: Path) -> None:
    with _mcp(mcp_script, dict(os.environ), request_timeout=0.5) as client:
        with pytest.raises(FlashbrowseMcpTimeoutError) as failure:
            client.call_tool("slow", {"seconds": 5})
        assert "tools/call" in str(failure.value)


def test_c33_an_oversized_line_fails_the_connection(mcp_script: Path) -> None:
    with _mcp(mcp_script, dict(os.environ), max_line_bytes=1024, max_response_line_bytes=1024) as client:
        with pytest.raises(FlashbrowseMcpError) as failure:
            client.call_tool("big", {"bytes": 65536})
        assert "1024" in str(failure.value)


def test_c34_close_is_idempotent_and_stops_the_server(mcp_script: Path) -> None:
    client = _mcp(mcp_script, dict(os.environ))
    pid = client._client._transport.process.pid if client._client is not None else None
    assert pid is not None
    client.close()
    client.close()
    deadline = time.time() + 5
    while alive(pid) and time.time() < deadline:
        time.sleep(0.05)
    assert not alive(pid)


def test_c35_notify_reaches_the_server(mcp_script: Path, tmp_path: Path) -> None:
    log = tmp_path / "notifications.jsonl"
    with _mcp(mcp_script, dict(os.environ, FAKE_MCP_LOG=str(log))) as client:
        client.notify("notifications/progress", {"progressToken": "t", "progress": 1})
        client.call_tool("echo", {})
    time.sleep(0.2)
    methods = [json.loads(line)["method"] for line in log.read_text(encoding="utf-8").splitlines() if line.strip()]
    assert "notifications/progress" in methods


# -- C38..C41: spec and packaging ------------------------------------------------


def test_c38_the_pin_is_the_published_release() -> None:
    root_pin = REPO_ROOT / "pins" / "native.json"
    payload = json.loads(root_pin.read_text(encoding="utf-8"))
    assert payload["tag"] == f"v{payload['version']}"
    assert payload["repository"] == "nhrbuilds/flashbrowse"
    names = set()
    for asset in payload["assets"]:
        assert asset["os"] in {"linux", "macos", "windows"}
        assert asset["arch"] in {"x86_64", "aarch64"}
        assert len(asset["sha256"]) == 64 and asset["sha256"] == asset["sha256"].lower()
        assert len(asset["binary_sha256"]) == 64
        assert asset["size"] > 1000
        names.add(asset["name"])
    assert len(names) == len(payload["assets"]) == 5
    package_copy = Path(__file__).resolve().parents[1] / "src" / "flashbrowse" / "_pins" / "native.json"
    assert package_copy.read_bytes() == root_pin.read_bytes()


def test_c39_every_spec_flag_is_reachable() -> None:
    from test_flag_parity import missing_typed_flags

    assert missing_typed_flags() == []


def test_c40_the_package_ships_its_types() -> None:
    import importlib.resources

    marker = importlib.resources.files("flashbrowse").joinpath("py.typed")
    assert marker.is_file()
    import mypy.api

    package = Path(__file__).resolve().parents[1] / "src" / "flashbrowse"
    stdout, stderr, code = mypy.api.run(["--strict", "--no-incremental", str(package)])
    assert code == 0, stdout + stderr


def test_c41_the_console_script_forwards_and_propagates(
    tmp_path: Path, isolated_env: Dict[str, str], recorder: Path
) -> None:
    from flashbrowse import cli

    script = write_script(tmp_path / "bin")
    env = dict(isolated_env, FLASHBROWSE_BIN=str(script), FAKE_RECORD=str(recorder))
    previous = {key: os.environ.get(key) for key in env}
    os.environ.update(env)
    try:
        assert cli.main(["--engine", "firefox", "open", "example.com"]) == 0
        assert last_argv(recorder)[:3] == ["--engine", "firefox", "open"]
        assert cli.main(["update"]) == 1
    finally:
        for key, value in previous.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value


@pytest.mark.integration
def test_c36_the_cli_surface_matches_the_binary(real_binary: str) -> None:
    completed = subprocess.run(
        [
            sys.executable,
            str(REPO_ROOT / "tools" / "generate_spec.py"),
            "--binary",
            real_binary,
            "--check",
            "--skip-tools",
        ],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=False,
    )
    assert completed.returncode == 0, completed.stderr.decode("utf-8", "replace")


@pytest.mark.integration
def test_c37_the_tool_surface_matches_the_server(real_binary: str) -> None:
    completed = subprocess.run(
        [sys.executable, str(REPO_ROOT / "tools" / "generate_spec.py"), "--binary", real_binary, "--check"],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=False,
    )
    assert completed.returncode == 0, completed.stderr.decode("utf-8", "replace")


def test_the_contract_is_fully_implemented() -> None:
    contract = json.loads((SPEC_DIR / "conformance.json").read_text(encoding="utf-8"))
    ids = [case["id"] for case in contract["cases"]]
    implemented = {name.split("_")[1].upper() for name in globals() if name.startswith("test_c")}
    missing = [case_id for case_id in ids if case_id not in implemented]
    assert not missing, f"conformance cases with no test: {missing}"
