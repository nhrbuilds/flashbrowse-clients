#!/usr/bin/env python3
"""An MCP server that misbehaves on purpose, chosen by FAKE_RAW_MODE.

It always answers `initialize` correctly so a client can get as far as
`tools/list`, and then breaks in exactly one way. Each mode exists because a
client has to survive it:

    invalid-json      answers with bytes that are not JSON
    unknown-id        answers with an id nobody asked for
    duplicate-id      answers the same id twice, with different results
    no-id             answers without an id at all
    partial           writes one line in two chunks with a pause between
    crlf              terminates every line with \\r\\n
    empty-line        writes a blank line before the response
    long-line         answers with a single line past any sane limit
    notify            sends a server-initiated notification before the response
    close-mid         closes stdout in the middle of a response
    exit-mid          exits during a response
    error-500         answers with a JSON-RPC error carrying data
"""

from __future__ import annotations

import json
import os
import sys
import time

MODE = os.environ.get("FAKE_RAW_MODE", "invalid-json")
TERMINATOR = b"\r\n" if MODE == "crlf" else b"\n"


def write_raw(data: bytes) -> None:
    sys.stdout.buffer.write(data)
    sys.stdout.buffer.flush()


def write_message(payload: dict) -> None:
    write_raw(json.dumps(payload).encode("utf-8") + TERMINATOR)


def text_result(request_id: object, text: str) -> dict:
    return {"content": [{"type": "text", "text": text}], "isError": False}


def handle_initialize(request_id: object) -> None:
    write_message(
        {
            "jsonrpc": "2.0",
            "id": request_id,
            "result": {
                "protocolVersion": "2025-06-18",
                "capabilities": {"tools": {}},
                "serverInfo": {"name": "raw-fake", "version": "0.0.1"},
            },
        }
    )


def misbehave(request_id: object) -> None:
    if MODE == "invalid-json":
        write_raw(b"this is not json at all\n")
        return
    if MODE == "unknown-id":
        write_message({"jsonrpc": "2.0", "id": 987654, "result": {"tools": []}})
        return
    if MODE == "duplicate-id":
        write_message({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}})
        write_message(
            {
                "jsonrpc": "2.0",
                "id": request_id,
                "result": {"tools": [{"name": "dup", "inputSchema": {"type": "object"}}]},
            }
        )
        return
    if MODE == "no-id":
        write_message({"jsonrpc": "2.0", "result": {"tools": []}})
        return
    if MODE == "partial":
        payload = json.dumps({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}}).encode("utf-8")
        half = len(payload) // 2
        write_raw(payload[:half])
        time.sleep(0.15)
        write_raw(payload[half:] + TERMINATOR)
        return
    if MODE == "empty-line":
        write_raw(TERMINATOR)
        write_message({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}})
        return
    if MODE == "long-line":
        write_message({"jsonrpc": "2.0", "id": request_id, "result": {"tools": [], "pad": "x" * 2_000_000}})
        return
    if MODE == "notify":
        write_message(
            {"jsonrpc": "2.0", "method": "notifications/message", "params": {"level": "info", "data": "hello"}}
        )
        write_message({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}})
        return
    if MODE == "close-mid":
        payload = json.dumps({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}}).encode("utf-8")
        write_raw(payload[: len(payload) // 2])
        sys.stdout.buffer.flush()
        os._exit(0)
    if MODE == "exit-mid":
        os._exit(3)
    if MODE == "split-utf8":
        # One multi-byte character split across two writes: a reader that
        # decodes per chunk instead of per line corrupts the text.
        message = {"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}}
        body = json.dumps(message, ensure_ascii=False).encode("utf-8")
        text = "\u00e9".encode("utf-8")
        payload = body[:-1] + b', "pad": "' + text + b'"}'
        cut = payload.index(text) + 1
        write_raw(payload[:cut])
        time.sleep(0.05)
        write_raw(payload[cut:] + TERMINATOR)
        return
    if MODE == "title-burst":
        # Two notifications in one write, then the response: a reader that only
        # keeps the last frame of a write loses the response.
        write_raw(
            b'{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info","data":"a"}}' + TERMINATOR
            + b'{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info","data":"b"}}' + TERMINATOR
            + json.dumps({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}}).encode("utf-8") + TERMINATOR
        )
        return
    if MODE == "early-response":
        # A response for an id the client never used, then the real one.
        write_message({"jsonrpc": "2.0", "id": 424242, "result": {"tools": []}})
        write_message(
            {
                "jsonrpc": "2.0",
                "id": request_id,
                "result": {"tools": [{"name": "real", "inputSchema": {"type": "object"}}]},
            }
        )
        return
    if MODE == "invalid-utf8":
        # A quote byte inside the string is not valid UTF-8 on its own.
        payload = b'{"jsonrpc":"2.0","id":' + str(request_id).encode()
        payload += b',"result":{"tools":[],"pad":"\xff\xfe"}}' + TERMINATOR
        write_raw(payload)
        return
    if MODE == "error-500":
        write_message(
            {
                "jsonrpc": "2.0",
                "id": request_id,
                "error": {"code": -32000, "message": "server exploded", "data": {"why": "because"}},
            }
        )
        return
    write_message({"jsonrpc": "2.0", "id": request_id, "result": {"tools": []}})


def main() -> int:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            message = json.loads(line)
        except ValueError:
            continue
        method = message.get("method")
        request_id = message.get("id")
        if method == "initialize":
            handle_initialize(request_id)
        elif method == "notifications/initialized":
            continue
        elif method == "tools/list":
            misbehave(request_id)
        elif method == "tools/call":
            misbehave(request_id)
        elif request_id is not None:
            misbehave(request_id)
    return 0


if __name__ == "__main__":
    sys.exit(main())
