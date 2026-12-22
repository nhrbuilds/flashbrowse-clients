#!/usr/bin/env python3
"""A stand-in for the flashbrowse executable, driven by FAKE_MODE.

Tests run this instead of the native binary so they can assert on argv, exit
codes, stderr, output volume, and timing without a browser.
"""

from __future__ import annotations

import json
import os
import signal
import subprocess
import sys
import time


def record(argv: list) -> None:
    destination = os.environ.get("FAKE_RECORD")
    if not destination:
        return
    with open(destination, "a", encoding="utf-8") as stream:
        stream.write(json.dumps({"argv": argv, "cwd": os.getcwd(), "pid": os.getpid(), "env": dict(os.environ)}) + "\n")


def main() -> int:
    argv = sys.argv[1:]
    record(argv)
    mode = os.environ.get("FAKE_MODE", "args")

    if os.environ.get("FAKE_DELETE_SESSION") == "1" and "--session-id" in argv:
        # Behave like the native `close`: the record goes away.
        session_id = argv[argv.index("--session-id") + 1]
        cache = os.environ.get("XDG_CACHE_HOME") or os.path.join(os.path.expanduser("~"), ".cache")
        path = os.path.join(cache, "flashbrowse", "sessions", f"{session_id}.json")
        try:
            os.unlink(path)
        except OSError:
            pass

    if mode == "args":
        sys.stdout.write(json.dumps(argv))
        return 0
    if mode == "raw":
        sys.stdout.write("flashbrowse 1.13.0 \n\n")
        return 0
    if mode == "version":
        sys.stdout.write("flashbrowse 1.13.0\n")
        return 0
    if mode == "fail":
        sys.stderr.write("boom: the page could not be opened\n")
        return 3
    if mode == "fail-empty":
        return 3
    if mode == "flood":
        chunk = b"x" * 65536
        total = int(os.environ.get("FAKE_BYTES", "2000000"))
        written = 0
        while written < total:
            sys.stdout.buffer.write(chunk)
            sys.stdout.buffer.flush()
            written += len(chunk)
        return 0
    if mode == "hang":
        sys.stdout.write("started\n")
        sys.stdout.flush()
        time.sleep(60)
        return 0
    if mode == "sleep":
        time.sleep(float(os.environ.get("FAKE_SLEEP", "5")))
        sys.stdout.write("done\n")
        return 0
    if mode == "exit":
        code = int(os.environ.get("FAKE_EXIT_CODE", "1"))
        sys.stderr.write(f"failing with {code}\n")
        return code
    if mode == "version-wrong":
        sys.stdout.write("flashbrowse 9.9.9\n")
        return 0
    if mode == "long-line":
        total = int(os.environ.get("FAKE_BYTES", "2000000"))
        sys.stdout.write("x" * total)
        sys.stdout.flush()
        return 0
    if mode == "stderr-flood":
        sys.stdout.write("the real output\n")
        for _ in range(int(os.environ.get("FAKE_STDERR_LINES", "500"))):
            sys.stderr.write("a noise line on stderr that should only be kept as a tail\n")
        return 0
    if mode == "ignore-term":
        import signal as _signal

        _signal.signal(_signal.SIGTERM, lambda *_: None)
        sys.stdout.write("ignoring SIGTERM\n")
        sys.stdout.flush()
        time.sleep(30)
        return 0
    if mode == "ignore-term-flood":
        # A child that refuses SIGTERM and keeps writing: only SIGKILL ends it.
        signal.signal(signal.SIGTERM, lambda *_: None)
        chunk = b"x" * 65536
        total = int(os.environ.get("FAKE_BYTES", "20000000"))
        written = 0
        while written < total:
            sys.stdout.buffer.write(chunk)
            sys.stdout.buffer.flush()
            written += len(chunk)
        time.sleep(30)
        return 0
    if mode == "spawn-child":
        # A command that leaves a descendant behind unless the whole group goes.
        child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
        destination = os.environ.get("FAKE_CHILD_RECORD")
        if destination:
            with open(destination, "w", encoding="utf-8") as stream:
                stream.write(str(child.pid))
        if os.environ.get("FAKE_IGNORE_TERM") == "1":
            signal.signal(signal.SIGTERM, lambda *_: None)
        sys.stdout.write("started\n")
        sys.stdout.flush()
        if os.environ.get("FAKE_FLOOD") == "1":
            chunk = b"x" * 65536
            written = 0
            while written < 20_000_000:
                sys.stdout.buffer.write(chunk)
                sys.stdout.buffer.flush()
                written += len(chunk)
        time.sleep(30)
        return 0
    if mode == "signal":
        os.kill(os.getpid(), signal.SIGTERM)
        time.sleep(5)
        return 1
    if mode == "env":
        sys.stdout.write(json.dumps({"cwd": os.getcwd(), "env": dict(os.environ)}))
        return 0
    if mode == "marker":
        with open(os.environ["FAKE_MARKER"], "a", encoding="utf-8") as stream:
            stream.write("ran\n")
        return 0
    sys.stderr.write(f"unknown FAKE_MODE {mode}\n")
    return 64


if __name__ == "__main__":
    sys.exit(main())
