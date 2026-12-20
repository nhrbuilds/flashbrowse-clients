#!/usr/bin/env python3
"""End-to-end proof against the published native release.

Downloads the pinned archive for this platform from GitHub, verifies it against
`pins/native.json`, extracts it, and then drives it: `--version`,
`doctor --json`, and an MCP `initialize` + `tools/list` handshake over stdio.
No browser is launched here; that is what the native release's own smoke and
soak runs are for, and they run elsewhere.

    python scripts/integration.py [--cache DIR] [--keep]

Exit code 0 means every step passed.
"""

from __future__ import annotations

import argparse
import json
import shutil
import sys
import tempfile
import time
from pathlib import Path
from typing import Dict, List, Optional

from flashbrowse import Flashbrowse, FlashbrowseOptions, McpClientOptions, native_pin
from flashbrowse.errors import FlashbrowseError

failures: List[str] = []


def step(name: str, detail: str) -> None:
    print(f"PASS  {name}: {detail}")


def fail(name: str, detail: str) -> None:
    failures.append(f"{name}: {detail}")
    print(f"FAIL  {name}: {detail}")


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", help="cache directory to download into (a temporary one by default)")
    parser.add_argument("--keep", action="store_true", help="keep the cache directory")
    args = parser.parse_args(argv)

    cache = Path(args.cache) if args.cache else Path(tempfile.mkdtemp(prefix="flashbrowse-py-integration-"))
    cache.mkdir(parents=True, exist_ok=True)
    pin = native_pin()
    print(f"pinned release: {pin['tag']} ({pin['version']}) at {pin['release_url']}")
    print(f"cache: {cache}")

    client = Flashbrowse(FlashbrowseOptions(cache_dir=str(cache)))

    started = time.time()
    try:
        executable = client.ensure_binary()
        elapsed = time.time() - started
        size = Path(executable).stat().st_size
        step("download+verify+extract", f"{executable} ({size} bytes) in {elapsed:.2f}s")
    except FlashbrowseError as error:
        fail("download+verify+extract", str(error))
        shutil.rmtree(cache, ignore_errors=True)
        return 1

    try:
        version = client.run(["--version"])
        if version.strip() == f"flashbrowse {pin['version']}":
            step("--version", repr(version))
        else:
            fail("--version", f"expected 'flashbrowse {pin['version']}', got {version!r}")
    except FlashbrowseError as error:
        fail("--version", str(error))

    started = time.time()
    try:
        report = json.loads(client.run(["doctor", "--json"]))
        elapsed = time.time() - started
        checks = report.get("checks", [])
        summary = ", ".join(f"{check['check']}={check['level']}" for check in checks)
        step("doctor --json", f"{len(checks)} checks in {elapsed:.2f}s: {summary}")
    except (FlashbrowseError, ValueError) as error:
        fail("doctor --json", str(error))

    started = time.time()
    try:
        with client.start_mcp_client(client_options=McpClientOptions(request_timeout=30.0)) as mcp:
            result = mcp.initialize()
            server = mcp.server_info
            step(
                "mcp initialize",
                f"protocol {result.protocol_version}, server {server.name} {server.version}",
            )
            listing = mcp.list_tools()
            names = [tool.name for tool in listing.tools]
            step("mcp tools/list", f"{len(names)} tools in {time.time() - started:.2f}s: {', '.join(names[:5])}...")
            missing = [name for name in ("browser_open", "browser_act", "browser_screenshot") if name not in names]
            if missing:
                fail("mcp tools/list", f"missing expected tools: {missing}")
            mcp.notify("notifications/progress", {"progressToken": "integration", "progress": 1})
            step("mcp notify", "notifications/progress accepted")
    except FlashbrowseError as error:
        fail("mcp handshake", str(error))

    started = time.time()
    try:
        again = client.resolve_binary()
        elapsed = time.time() - started
        if Path(again).resolve() == Path(executable).resolve():
            step("cache reuse", f"resolved the verified copy in {elapsed:.2f}s without downloading")
        else:
            fail("cache reuse", f"resolved {again}, expected {executable}")
    except FlashbrowseError as error:
        fail("cache reuse", str(error))

    if not args.keep and args.cache is None:
        shutil.rmtree(cache, ignore_errors=True)

    if failures:
        print("\nFAILED")
        for failure in failures:
            print(f" - {failure}")
        return 1
    print(f"\nOK  every step passed against {pin['tag']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
