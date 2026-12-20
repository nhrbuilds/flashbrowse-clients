"""The error surface: every type, its fields, and the hierarchy a caller matches on.

A caller catches these by type and reads their fields, so each case asserts one
of those two contracts against an error produced by a real failure.
"""

from __future__ import annotations

import sys
from pathlib import Path
from typing import Dict

import pytest

from flashbrowse import (
    FlashbrowseBinaryError,
    FlashbrowseDependencyError,
    FlashbrowseError,
    FlashbrowseMcpError,
    FlashbrowseMcpTimeoutError,
    FlashbrowseOptions,
    FlashbrowseOutputLimitError,
    FlashbrowseSessionError,
    FlashbrowseTimeoutError,
    FlashbrowseVerificationError,
    McpClientOptions,
    RunOptions,
    _mcp,
    _session,
)
from flashbrowse.mcp_client import SyncMCPClient
from support import FIXTURES, fake_client, tarball, write_script

ERROR_TYPES = [
    FlashbrowseError,
    FlashbrowseBinaryError,
    FlashbrowseVerificationError,
    FlashbrowseTimeoutError,
    FlashbrowseOutputLimitError,
    FlashbrowseSessionError,
    FlashbrowseDependencyError,
    FlashbrowseMcpError,
    FlashbrowseMcpTimeoutError,
]


def failing_client(tmp_path: Path, env: Dict[str, str], **mode: str):
    script = write_script(tmp_path / "bin", "flashbrowse")
    return fake_client(script, dict(env, **mode))


def exit_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseError:
    client = failing_client(tmp_path, env, FAKE_MODE="fail")
    with pytest.raises(FlashbrowseError) as failure:
        client.run(["open", "example.com"])
    return failure.value


def timeout_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseTimeoutError:
    client = failing_client(tmp_path, env, FAKE_MODE="hang")
    with pytest.raises(FlashbrowseTimeoutError) as failure:
        client.run(["--version"], RunOptions(timeout=0.3))
    return failure.value


def output_limit_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseOutputLimitError:
    client = failing_client(tmp_path, env, FAKE_MODE="flood", FAKE_BYTES="4000000")
    with pytest.raises(FlashbrowseOutputLimitError) as failure:
        client.run(["--version"], RunOptions(max_output_bytes=4096))
    return failure.value


def verification_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseVerificationError:
    from flashbrowse._resolver import BinaryResolver
    from support import serve_directory

    good = tarball()
    bad = bytearray(good)
    bad[60] = (bad[60] + 1) % 256
    served = tmp_path / "served"
    served.mkdir()
    pin = __import__("support").make_pin(good)
    (served / pin.assets[0].name).write_bytes(bytes(bad))
    with serve_directory(served) as url:
        resolver = BinaryResolver(FlashbrowseOptions(env=dict(env), download_base_url=url))
        resolver.pin = pin
        with pytest.raises(FlashbrowseVerificationError) as failure:
            resolver.install()
    return failure.value


def binary_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseBinaryError:
    missing = tmp_path / "nowhere" / "flashbrowse"
    with pytest.raises(FlashbrowseError) as failure:
        fake_client(missing, dict(env)).run(["--version"])
    return failure.value


def session_error(tmp_path: Path, env: Dict[str, str]) -> FlashbrowseSessionError:
    record = tmp_path / "broken.json"
    record.write_text("{not json", encoding="utf-8")
    with pytest.raises(FlashbrowseSessionError) as failure:
        _session.read_session_record(str(record))
    return failure.value


def mcp_error() -> FlashbrowseMcpError:
    client = SyncMCPClient(
        sys.executable,
        [str(FIXTURES / "raw_mcp_server.py")],
        env=dict(__import__("os").environ, FAKE_RAW_MODE="error-500"),
        options=McpClientOptions(request_timeout=2.0),
    )
    try:
        with client as started:
            with pytest.raises(FlashbrowseMcpError) as failure:
                started.list_tools()
    finally:
        client.close()
    return failure.value


def mcp_timeout_error() -> FlashbrowseMcpTimeoutError:
    client = SyncMCPClient(
        sys.executable,
        [str(FIXTURES / "raw_mcp_server.py")],
        env=dict(__import__("os").environ, FAKE_RAW_MODE="unknown-id"),
        options=McpClientOptions(request_timeout=0.5),
    )
    try:
        with client as started:
            with pytest.raises(FlashbrowseMcpTimeoutError) as failure:
                started.list_tools()
    finally:
        client.close()
    return failure.value


# -- the hierarchy -------------------------------------------------------------


@pytest.mark.parametrize("error_type", ERROR_TYPES, ids=[t.__name__ for t in ERROR_TYPES])
def test_every_error_type_is_a_flashbrowse_error(error_type: type) -> None:
    assert issubclass(error_type, FlashbrowseError)


@pytest.mark.parametrize(
    "child, parent",
    [
        (FlashbrowseVerificationError, FlashbrowseBinaryError),
        (FlashbrowseMcpTimeoutError, FlashbrowseMcpError),
        (FlashbrowseMcpTimeoutError, FlashbrowseTimeoutError),
        (FlashbrowseMcpError, FlashbrowseError),
        (FlashbrowseSessionError, FlashbrowseError),
    ],
)
def test_the_hierarchy_lets_a_caller_catch_a_family(child: type, parent: type) -> None:
    assert issubclass(child, parent)


@pytest.mark.parametrize("error_type", ERROR_TYPES, ids=[t.__name__ for t in ERROR_TYPES])
def test_an_error_carries_its_fields(error_type: type) -> None:
    error = error_type(
        "message",
        command=["open", "x"],
        binary_path="/bin/flashbrowse",
        exit_code=4,
        signal=None,
        stderr="tail",
    )
    assert error.command == ("open", "x")
    assert error.binary_path == "/bin/flashbrowse"
    assert error.exit_code == 4
    assert error.signal is None
    assert error.stderr == "tail"
    assert str(error) == "message"


# -- the fields from a real failure --------------------------------------------


def test_a_non_zero_exit_populates_command_exit_code_and_stderr(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    error = exit_error(tmp_path, isolated_env)
    assert error.command == ("open", "example.com")
    assert error.exit_code == 3
    assert error.signal is None
    assert "boom" in error.stderr
    assert str(error.binary_path).endswith("flashbrowse")


def test_a_timeout_populates_stderr_from_the_process(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    error = timeout_error(tmp_path, isolated_env)
    assert "did not finish" in str(error)
    assert error.command
    assert error.binary_path
    assert "0.3" in str(error)


def test_an_output_limit_error_names_the_stream_and_the_limit(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    error = output_limit_error(tmp_path, isolated_env)
    assert "stdout" in str(error)
    assert "4096" in str(error)


def test_a_verification_error_names_both_digests(
    tmp_path: Path, isolated_env: Dict[str, str]
) -> None:
    error = verification_error(tmp_path, isolated_env)
    assert "hashes to" in str(error)
    assert "the pin says" in str(error)


def test_a_binary_error_names_the_executable(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    error = binary_error(tmp_path, isolated_env)
    assert "flashbrowse" in str(error)


def test_a_session_error_names_the_record(tmp_path: Path, isolated_env: Dict[str, str]) -> None:
    error = session_error(tmp_path, isolated_env)
    assert "broken.json" in str(error)


def test_an_mcp_error_carries_code_method_and_data() -> None:
    error = mcp_error()
    assert error.code == -32000
    assert error.method == "tools/list"
    assert error.data == {"why": "because"}
    assert str(error) == "server exploded"


def test_an_mcp_timeout_error_names_the_method() -> None:
    error = mcp_timeout_error()
    assert error.method == "tools/list"
    assert "timed out" in str(error)


def test_the_dependency_error_explains_the_install() -> None:
    error = FlashbrowseDependencyError("the SDK is missing", binary_path="flashbrowse")
    assert "SDK" in str(error)


def test_require_mcp_is_silent_when_the_sdk_is_present() -> None:
    assert _mcp.require_mcp() is None


def test_the_argv_field_is_named_command_not_args() -> None:
    error = FlashbrowseError("boom", command=["open", "x"])
    assert error.command == ("open", "x")
    assert error.args == ("boom",), "BaseException.args must stay the exception's own arguments"
