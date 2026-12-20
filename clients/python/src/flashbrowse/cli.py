"""The `flashbrowse-py` console script: a passthrough to the native CLI.

Arguments are forwarded unchanged and stdio is inherited, so `flashbrowse-py mcp`
is a usable MCP server entry point and `flashbrowse-py open example.com` prints
what the native command prints. The exit code is the child's.

`update` without `--check` is refused here: a pip-managed install owns the
binary, and a self update would replace it with a copy pip does not know about.
"""

from __future__ import annotations

import signal
import sys
from typing import List, Optional, Sequence

from .client import UPDATE_HINT, Flashbrowse
from .errors import FlashbrowseError
from .options import SpawnOptions

COMMANDS = frozenset({"mcp", "open", "act", "dump", "bench", "setup", "doctor", "stats", "update", "close"})

# Flags that take a value. Their value must be skipped while scanning, or a
# value such as "firefox" would be mistaken for the command word. This mirrors
# the value-taking options of the native `Cli` struct and is checked against
# spec/cli-flags.json by tests/test_flag_parity.py.
VALUE_FLAGS = frozenset(
    {
        "--engine",
        "--chrome-path",
        "--firefox-path",
        "--chrome-variant",
        "--resource-policy",
        "--stealth-profile",
        "--log-format",
        "--tree-format",
        "--bidi-url",
        "--wss-ca-file",
        "--auto-outline-tokens",
        "--section",
    }
)


def is_update_command(args: Sequence[str]) -> bool:
    index = 0
    while index < len(args):
        argument = args[index]
        index += 1
        if argument in COMMANDS:
            return argument == "update"
        if argument in VALUE_FLAGS:
            index += 1
        elif not argument.startswith("-"):
            return False
    return False


def signal_exit_code(number: int) -> int:
    return 128 + number


def main(argv: Optional[Sequence[str]] = None) -> int:
    """Forward arguments to the native CLI and return its exit code."""
    args: List[str] = list(sys.argv[1:] if argv is None else argv)
    requests_help = "--help" in args or "-h" in args
    if is_update_command(args) and not requests_help and "--check" not in args:
        sys.stderr.write(f"{UPDATE_HINT}\n")
        return 1

    client = Flashbrowse()
    try:
        child = client.spawn(args, SpawnOptions(inherit=True))
    except FlashbrowseError as error:
        sys.stderr.write(f"flashbrowse: {error}\n")
        return 1

    def forward(signum: int, _frame: object) -> None:
        try:
            child.send_signal(signum)
        except OSError:
            pass

    previous = {}
    for signum in (signal.SIGINT, signal.SIGTERM):
        try:
            previous[signum] = signal.signal(signum, forward)
        except (ValueError, OSError):
            pass

    try:
        code = child.wait()
    finally:
        for signum, handler in previous.items():
            try:
                signal.signal(signum, handler)
            except (ValueError, OSError):
                pass
    if code < 0:
        return signal_exit_code(-code)
    return code


if __name__ == "__main__":  # pragma: no cover - exercised through the console script
    sys.exit(main())
