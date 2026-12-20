#!/usr/bin/env python3
"""A minimal MCP stdio server, enough to exercise a client without a browser.

Behaviour is chosen with environment variables:

    FAKE_MCP_PROTOCOL      the revision to answer initialize with (default 2025-06-18)
    FAKE_MCP_LOG           a file every notification method is appended to
    FAKE_MCP_PAGE_TOOLS    "1" to answer tools/list in two pages with a cursor
"""

from __future__ import annotations

import json
import os
import sys
import time

TOOLS = [
    {
        "name": "echo",
        "title": "Echo",
        "description": "Returns the arguments it was given.",
        "inputSchema": {"type": "object", "properties": {"text": {"type": "string"}}, "additionalProperties": True},
    },
    {
        "name": "slow",
        "title": "Slow",
        "description": "Answers after a delay.",
        "inputSchema": {"type": "object", "properties": {"seconds": {"type": "number"}}, "required": ["seconds"]},
    },
    {
        "name": "fail",
        "title": "Fail",
        "description": "Answers with a JSON-RPC error.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "isfailure",
        "title": "Tool level failure",
        "description": "Answers with isError true.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "big",
        "title": "Big",
        "description": "Answers with a large text payload.",
        "inputSchema": {"type": "object", "properties": {"bytes": {"type": "integer"}}},
    },
    {
        "name": "crash",
        "title": "Crash",
        "description": "Ends the server process.",
        "inputSchema": {"type": "object", "properties": {}},
    },
]


def emit(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload) + "\n")
    sys.stdout.flush()


def result(request_id: object, payload: dict) -> None:
    emit({"jsonrpc": "2.0", "id": request_id, "result": payload})


def text_result(request_id: object, text: str, is_error: bool = False) -> None:
    body = {"content": [{"type": "text", "text": text}], "isError": is_error}
    result(request_id, body)


def log_notification(method: str, params: object) -> None:
    destination = os.environ.get("FAKE_MCP_LOG")
    if not destination:
        return
    with open(destination, "a", encoding="utf-8") as stream:
        stream.write(json.dumps({"method": method, "params": params}) + "\n")


def handle(message: dict) -> None:
    method = message.get("method")
    request_id = message.get("id")
    params = message.get("params") or {}

    if method == "initialize":
        offered = params.get("protocolVersion")
        version = os.environ.get("FAKE_MCP_PROTOCOL") or "2025-06-18"
        result(
            request_id,
            {
                "protocolVersion": version,
                "capabilities": {"tools": {"listChanged": False}},
                "serverInfo": {"name": "fake-flashbrowse", "version": "9.9.9"},
                "instructions": f"offered {offered}",
            },
        )
        return
    if method == "notifications/initialized":
        log_notification("notifications/initialized", params)
        return
    if request_id is None:
        log_notification(str(method), params)
        return
    if method == "tools/list":
        if os.environ.get("FAKE_MCP_PAGE_TOOLS") == "1" and not params.get("cursor"):
            result(request_id, {"tools": TOOLS[:2], "nextCursor": "page-2"})
            return
        tools = TOOLS[2:] if os.environ.get("FAKE_MCP_PAGE_TOOLS") == "1" else TOOLS
        result(request_id, {"tools": tools})
        return
    if method == "tools/call":
        name = params.get("name")
        arguments = params.get("arguments") or {}
        if name == "echo":
            text_result(request_id, json.dumps(arguments, sort_keys=True))
            return
        if name == "slow":
            time.sleep(float(arguments.get("seconds", 5)))
            text_result(request_id, "done")
            return
        if name == "fail":
            emit(
                {
                    "jsonrpc": "2.0",
                    "id": request_id,
                    "error": {
                        "code": -32602,
                        "message": "invalid params for tool 'fail'",
                        "data": {"tool": "fail", "reason": "deliberate"},
                    },
                }
            )
            return
        if name == "isfailure":
            text_result(request_id, "the page did not load", is_error=True)
            return
        if name == "big":
            text_result(request_id, "x" * int(arguments.get("bytes", 4096)))
            return
        if name == "crash":
            os._exit(1)
        text_result(request_id, f"unknown tool {name}", is_error=True)
        return
    emit({"jsonrpc": "2.0", "id": request_id, "error": {"code": -32601, "message": f"no method {method}"}})


def main() -> int:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            message = json.loads(line)
        except ValueError:
            emit({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": "parse error"}})
            continue
        handle(message)
    return 0


if __name__ == "__main__":
    sys.exit(main())
