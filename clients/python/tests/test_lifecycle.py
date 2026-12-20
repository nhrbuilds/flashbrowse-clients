"""Lifecycle: starting, closing, and what a cycle leaves behind.

A wrapper that leaks a thread or a child process per MCP client will look fine
in a single test and fail in a long session, so these cases assert the residue
of repeated cycles rather than only that one cycle works.
"""

from __future__ import annotations

import os
import sys
import threading
import time
from pathlib import Path
from typing import Any, List

import pytest

from flashbrowse import FlashbrowseMcpError, McpClientOptions
from flashbrowse.mcp_client import SyncMCPClient

FIXTURES = Path(__file__).resolve().parent / "fixtures"


def make_client(**options: Any) -> SyncMCPClient:
    settings: Any = {"request_timeout": 5.0, "initialize_timeout": 10.0, "shutdown_timeout": 2.0}
    settings.update(options)
    return SyncMCPClient(
        sys.executable,
        [str(FIXTURES / "fake_mcp_server.py")],
        env=dict(os.environ),
        options=McpClientOptions(**settings),
    )


def worker_threads() -> List[str]:
    return [
        thread.name
        for thread in threading.enumerate()
        if thread is not threading.current_thread() and thread.name.startswith("flashbrowse")
    ]


def test_a_single_cycle_starts_and_closes() -> None:
    client = make_client()
    client.start()
    try:
        assert client.initialize() is not None
    finally:
        client.close()
    assert worker_threads() == []


@pytest.mark.parametrize("cycles", [3, 5])
def test_repeated_cycles_leak_no_thread(cycles: int) -> None:
    baseline = threading.active_count()
    for _ in range(cycles):
        client = make_client()
        client.start()
        try:
            assert client.list_tools().tools is not None
        finally:
            client.close()
    deadline = time.time() + 5
    while threading.active_count() > baseline and time.time() < deadline:
        time.sleep(0.05)
    assert threading.active_count() <= baseline, (
        f"{threading.active_count() - baseline} thread(s) survived {cycles} cycles"
    )


@pytest.mark.parametrize("cycles", [3, 5])
def test_repeated_cycles_leak_no_server_process(cycles: int) -> None:
    pids: List[int] = []
    for _ in range(cycles):
        client = make_client()
        client.start()
        try:
            pids.append(client._client._transport.process.pid)  # type: ignore[union-attr]
        finally:
            client.close()
    deadline = time.time() + 5
    for pid in pids:
        while _alive(pid) and time.time() < deadline:
            time.sleep(0.05)
        assert not _alive(pid), f"server {pid} outlived its client"


def _alive(pid: int) -> bool:
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


def test_close_twice_is_allowed() -> None:
    client = make_client()
    client.start()
    client.close()
    client.close()
    client.close()


def test_close_without_start_is_allowed() -> None:
    make_client().close()


def test_close_during_an_in_flight_request_does_not_hang() -> None:
    client = make_client(request_timeout=10.0)
    client.start()
    results: List[str] = []

    def slow_call() -> None:
        try:
            client.call_tool("slow", {"seconds": 5})
            results.append("returned")
        except FlashbrowseMcpError:
            results.append("errored")

    worker = threading.Thread(target=slow_call)
    worker.start()
    time.sleep(0.2)
    started = time.time()
    client.close()
    worker.join(timeout=10)
    assert time.time() - started < 10, "close waited for the far timeout"
    assert not worker.is_alive(), "the in-flight call never returned"
    assert results and results[0] in {"returned", "errored"}


def test_a_closed_client_refuses_new_work() -> None:
    client = make_client()
    client.start()
    client.close()
    with pytest.raises(FlashbrowseMcpError):
        client.call_tool("echo", {})


def test_a_closed_client_refuses_to_restart_itself() -> None:
    client = make_client()
    client.start()
    client.close()
    with pytest.raises(FlashbrowseMcpError):
        client.start()


def test_a_new_client_starts_cleanly_after_one_closed() -> None:
    first = make_client()
    first.start()
    first.close()
    second = make_client()
    second.start()
    try:
        assert second.list_tools().tools is not None
    finally:
        second.close()


def test_the_sdk_reports_the_protocol_the_server_chose() -> None:
    client = make_client()
    client.start()
    try:
        assert client.negotiated_protocol_version == "2025-06-18"
        assert client.server_info.name == "fake-flashbrowse"
    finally:
        client.close()
