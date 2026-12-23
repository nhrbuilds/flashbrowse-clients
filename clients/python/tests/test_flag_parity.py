"""Flag parity: every flag the binary accepts is reachable from the typed API.

This is the gate that keeps the wrapper honest as the native CLI grows: the
list of flags comes from `spec/cli-flags.json`, which is generated from the
binary's own `--help`, and the rendered arguments come from the same builders
the client uses, with every option set.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Dict, List, Set, Tuple

from flashbrowse._args import command_args, global_args, tree_args
from flashbrowse.cli import VALUE_FLAGS
from flashbrowse.options import (
    DumpOptions,
    GlobalOptions,
    McpOptions,
    OpenOptions,
    SetupOptions,
    StatsOptions,
)

SPEC = Path(__file__).resolve().parents[3] / "spec" / "cli-flags.json"

# The two flags the binary owns rather than any typed option: they are handled
# by the CLI front end, and the passthrough forwards them.
SELF_FLAGS = {"--help", "--version"}


def load_spec() -> Dict:
    return json.loads(SPEC.read_text(encoding="utf-8"))


def _flags(argv: List[str]) -> Set[str]:
    found: Set[str] = set()
    for argument in argv:
        if argument.startswith("--"):
            found.add(argument.split("=", 1)[0])
    return found


def populated_global() -> GlobalOptions:
    return GlobalOptions(
        engine="firefox",
        chrome_path="/opt/chrome",
        firefox_path="/opt/firefox",
        chrome_variant="full",
        wss_ca_file="/tmp/ca.pem",
        wss_insecure=True,
        text_only=True,
        full_render=True,
        resource_policy="full-render",
        stealth_profile="windows",
        no_sandbox=True,
        allow_file=True,
        allow_link_local=True,
        tree_format="compact",
        verbose=True,
        log_format="json",
    )


def populated_tree() -> OpenOptions:
    return OpenOptions(
        geometry=True,
        max_depth=3,
        target=5,
        out="/tmp/tree.txt",
        auto_outline_tokens=100,
        section="s2",
        page=40,
        outline=True,
    )


def rendered_flags() -> Tuple[Set[str], Dict[str, Set[str]]]:
    """The flags the typed API renders, globally and per command."""
    global_flags = _flags(global_args(populated_global()))
    tree = populated_tree()
    per_command: Dict[str, Set[str]] = {
        "open": _flags(
            command_args(
                "open",
                (
                    ("--session-id", "demo"),
                    ("--cdp-url", "ws://127.0.0.1:9222"),
                    ("--bidi-url", "ws://127.0.0.1:9223"),
                    ("--user-data-dir", "/tmp/profile"),
                ),
            )
            + tree_args(tree)
        ),
        "act": _flags(
            command_args(
                "act",
                (
                    ("--session-id", "demo"),
                    ("--action", "fill"),
                    ("--value", "text"),
                    ("--auto-outline-tokens", "100"),
                    ("--section", "s2"),
                    ("--page", "40"),
                ),
            )
            + ["--outline"]
        ),
        "dump": _flags(
            command_args("dump", (("--format", "markdown"), ("--min-words", "5"),))
            + ["--no-prune", "--strict"]
            + tree_args(
                DumpOptions(
                    geometry=True,
                    max_depth=3,
                    target=5,
                    out="/tmp/x",
                    auto_outline_tokens=100,
                    section="s2",
                    page=40,
                    outline=True,
                )
            )
        ),
        "bench": _flags(["bench", "--geometry"]),
        "setup": _flags(command_args("setup", (("--chrome", "full"),)) + ["--force"]),
        "doctor": _flags(["doctor", "--json"]),
        "stats": _flags(command_args("stats", (("--limit", "10"),)) + ["--json"]),
        "update": _flags(["update", "--check"]),
        "close": _flags(command_args("close", (("--session-id", "demo"),))),
        "mcp": _flags(
            command_args(
                "mcp",
                (
                    ("--cdp-url", "ws://127.0.0.1:9222"),
                    ("--bidi-url", "ws://127.0.0.1:9223"),
                    ("--user-data-dir", "/tmp/profile"),
                    ("--storage-state-root", "/tmp/state"),
                    ("--file-root", "/tmp/files"),
                ),
            )
        ),
    }
    _ = (McpOptions, SetupOptions, StatsOptions)
    return global_flags, per_command


def missing_typed_flags() -> List[str]:
    """Spec flags no typed option renders, as '<command> <flag>' strings."""
    spec = load_spec()
    global_rendered, per_command = rendered_flags()
    spec_global = {flag["name"] for flag in spec["global"]["flags"]} - SELF_FLAGS
    missing: List[str] = []
    for name in sorted(spec_global - global_rendered):
        missing.append(f"global {name}")
    for command, entry in spec["commands"].items():
        accepted = {flag["name"] for flag in entry["flags"]} - SELF_FLAGS - spec_global
        rendered = per_command.get(command, set())
        for name in sorted(accepted - rendered):
            missing.append(f"{command} {name}")
    return missing


def unreachable_spec_flags() -> List[str]:
    """Flags a typed option renders that the binary does not accept."""
    spec = load_spec()
    global_rendered, per_command = rendered_flags()
    spec_global = {flag["name"] for flag in spec["global"]["flags"]}
    extra = sorted(global_rendered - spec_global)
    for command, entry in spec["commands"].items():
        accepted = {flag["name"] for flag in entry["flags"]}
        extra.extend(f"{command} {name}" for name in sorted(per_command.get(command, set()) - accepted))
    return extra


def test_every_flag_is_typed() -> None:
    assert missing_typed_flags() == []


def test_no_typed_flag_is_unknown() -> None:
    assert unreachable_spec_flags() == []


def test_value_flags_track_the_binary() -> None:
    spec = load_spec()
    takes_value: Set[str] = set()
    for entry in [spec["global"], *spec["commands"].values()]:
        for flag in entry["flags"]:
            if flag["value"]:
                takes_value.add(flag["name"])
    assert VALUE_FLAGS <= takes_value
    # The scan only runs before the command word, so it has to know every
    # global flag that consumes the following argument. `--no-sandbox`,
    # `--allow-file` and `--allow-link-local` take an optional value that is
    # always written joined, so they never consume the next argv entry.
    global_value = {
        flag["name"] for flag in spec["global"]["flags"] if flag["value"] and not flag["optional_value"]
    }
    assert global_value <= VALUE_FLAGS
