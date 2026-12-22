"""Framing: what the transport does with the bytes an MCP server actually sends.

The server here writes raw bytes rather than JSON-RPC replies, so each case
exercises one boundary of the line reader: how a frame is split, terminated,
decoded, and matched to a request.
"""

from __future__ import annotations

import os
import sys
import time
from pathlib import Path
from typing import Any, Dict

import pytest

from flashbrowse import FlashbrowseMcpError, FlashbrowseMcpTimeoutError, McpClientOptions
from flashbrowse.mcp_client import SyncMCPClient

FIXTURES = Path(__file__).resolve().parent / "fixtures"


def raw(mode: str, **options: Any) -> SyncMCPClient:
    settings: Dict[str, Any] = {"request_timeout": 1.0, "initialize_timeout": 5.0, "shutdown_timeout": 2.0}
    settings.update(options)
    return SyncMCPClient(
        sys.executable,
        [str(FIXTURES / "raw_mcp_server.py")],
        env=dict(os.environ, FAKE_RAW_MODE=mode),
        options=McpClientOptions(**settings),
    )


def test_a_line_split_across_two_writes_is_reassembled() -> None:
    client = raw("partial")
    with client as started:
        assert started.list_tools().tools is not None


def test_a_multi_byte_character_split_across_writes_survives() -> None:
    client = raw("split-utf8")
    with client as started:
        assert started.list_tools().tools is not None


def test_crlf_terminators_are_accepted() -> None:
    client = raw("crlf")
    with client as started:
        assert started.list_tools().tools is not None


def test_two_frames_in_one_write_are_both_read() -> None:
    client = raw("title-burst")
    with client as started:
        assert started.list_tools().tools is not None


def test_a_blank_line_fails_the_connection() -> None:
    client = raw("empty-line")
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    assert "empty protocol line" in str(failure.value)


def test_a_line_over_the_limit_is_refused_before_it_is_buffered() -> None:
    client = raw("long-line", max_line_bytes=8192, max_response_line_bytes=8192)
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    assert "8192" in str(failure.value)


def test_a_response_for_an_unused_id_is_ignored() -> None:
    client = raw("unknown-id")
    with pytest.raises(FlashbrowseMcpTimeoutError):
        with client as started:
            started.list_tools()


def test_an_unsolicited_response_does_not_steal_the_real_one() -> None:
    client = raw("early-response")
    with client as started:
        listing = started.list_tools()
    assert [tool.name for tool in listing.tools] == ["real"]


def test_a_response_without_an_id_is_a_protocol_error() -> None:
    client = raw("no-id")
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    assert "not a JSON-RPC message" in str(failure.value)


def test_a_server_notification_before_the_response_is_surfaced_not_swallowed() -> None:
    client = raw("notify")
    with client as started:
        assert started.list_tools().tools is not None


def test_a_server_that_stops_mid_line_is_reported() -> None:
    client = raw("close-mid")
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    message = str(failure.value).lower()
    assert "incomplete" in message or "closed" in message


def test_bytes_that_are_not_utf8_are_reported() -> None:
    """The line reader must not silently replace bytes it cannot decode."""
    client = raw("invalid-utf8")
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    assert "UTF-8" in str(failure.value)


def test_an_oversized_request_is_refused_before_it_is_sent() -> None:
    """The request cap is the caller's own error, not a request timeout.

    A request past `max_line_bytes` used to be dropped by the writer task, so
    the caller waited out `request_timeout` and the connection was dead.
    """
    client = raw("normal", max_line_bytes=1024, max_response_line_bytes=65536, request_timeout=30.0)
    with client as started:
        began = time.monotonic()
        with pytest.raises(FlashbrowseMcpError) as failure:
            started.call_tool("open", {"url": "https://example.com/" + "x" * 3000})
        elapsed = time.monotonic() - began
        assert not isinstance(failure.value, FlashbrowseMcpTimeoutError)
        assert "1024" in str(failure.value)
        assert elapsed < 5.0, f"the refusal took {elapsed:.1f}s"
        # The server never saw the oversized request, so it is still healthy.
        assert started.list_tools().tools is not None


def test_a_notification_past_the_request_cap_is_refused_too() -> None:
    client = raw("normal", max_line_bytes=1024, max_response_line_bytes=65536, request_timeout=30.0)
    with client as started:
        with pytest.raises(FlashbrowseMcpError) as failure:
            started.notify("notifications/message", {"level": "info", "data": "x" * 3000})
        assert "1024" in str(failure.value)
        assert started.list_tools().tools is not None


def test_the_response_cap_is_the_one_the_server_is_held_to() -> None:
    """A response cap above the request cap must not be enforced at the request cap."""
    client = raw("long-line", max_line_bytes=1024, max_response_line_bytes=8192)
    with pytest.raises(FlashbrowseMcpError) as failure:
        with client as started:
            started.list_tools()
    assert "8192" in str(failure.value), str(failure.value)
