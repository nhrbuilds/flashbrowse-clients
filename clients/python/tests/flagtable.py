"""The table that maps every spec flag to the option that renders it.

`test_flag_matrix.py` walks this table, so the matrix cannot drift from the
spec without a failing test: an entry naming a field that does not exist, or a
flag the spec does not list, is itself a case.
"""

from __future__ import annotations

import json
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple, Type

from flashbrowse import (
    ActOptions,
    BenchOptions,
    CloseOptions,
    DoctorOptions,
    DumpOptions,
    Flashbrowse,
    FlashbrowseOptions,
    McpOptions,
    OpenOptions,
    SetupOptions,
    StatsOptions,
    UpdateOptions,
)

SPEC = Path(__file__).resolve().parents[3] / "spec" / "cli-flags.json"


def load_spec() -> Dict[str, Any]:
    return json.loads(SPEC.read_text(encoding="utf-8"))


@dataclass(frozen=True)
class FlagCase:
    """One flag, the option field that renders it, and a value that sets it."""

    command: str
    flag: str
    field: str
    value: Any
    scope: str  # "global" or the command's own option object
    required: bool = False

    @property
    def id(self) -> str:
        return f"{self.command}:{self.flag}"


# Global options, rendered before the command word for every command.
GLOBAL_FLAGS: Dict[str, Tuple[str, Any]] = {
    "--engine": ("engine", "firefox"),
    "--chrome-path": ("chrome_path", "/opt/chrome/chrome"),
    "--firefox-path": ("firefox_path", "/opt/firefox/firefox"),
    "--chrome-variant": ("chrome_variant", "full"),
    "--text-only": ("text_only", True),
    "--full-render": ("full_render", True),
    "--resource-policy": ("resource_policy", "full-render"),
    "--stealth-profile": ("stealth_profile", "windows"),
    "--wss-ca-file": ("wss_ca_file", "/tmp/ca.pem"),
    "--wss-insecure": ("wss_insecure", True),
    "--no-sandbox": ("no_sandbox", True),
    "--allow-file": ("allow_file", True),
    "--allow-link-local": ("allow_link_local", True),
    "--verbose": ("verbose", True),
    "--log-format": ("log_format", "json"),
    "--tree-format": ("tree_format", "compact"),
}

# Per-command flags and the option field each one comes from.
COMMAND_FLAGS: Dict[str, Dict[str, Tuple[str, Any]]] = {
    "open": {
        "--session-id": ("session_id", "demo"),
        "--cdp-url": ("cdp_url", "ws://127.0.0.1:9222/devtools/browser/x"),
        "--bidi-url": ("bidi_url", "ws://127.0.0.1:9223"),
        "--user-data-dir": ("user_data_dir", "/tmp/profile"),
        "--geometry": ("geometry", True),
        "--max-depth": ("max_depth", 3),
        "--target": ("target", 5),
        "--outline": ("outline", True),
        "--auto-outline-tokens": ("auto_outline_tokens", 120),
        "--section": ("section", "s2"),
        "--page": ("page", 40),
        "--out": ("out", "/tmp/tree.txt"),
    },
    "act": {
        "--session-id": ("session_id", "demo"),
        "--action": ("action", "fill"),
        "--value": ("value", "text to type"),
        "--outline": ("outline", True),
        "--auto-outline-tokens": ("auto_outline_tokens", 120),
        "--section": ("section", "s2"),
        "--page": ("page", 40),
    },
    "dump": {
        "--format": ("format", "axtree"),
        "--no-prune": ("no_prune", True),
        "--strict": ("strict", True),
        "--min-words": ("min_words", 12),
        "--geometry": ("geometry", True),
        "--max-depth": ("max_depth", 3),
        "--target": ("target", 5),
        "--outline": ("outline", True),
        "--auto-outline-tokens": ("auto_outline_tokens", 120),
        "--section": ("section", "s2"),
        "--page": ("page", 40),
        "--out": ("out", "/tmp/page.txt"),
    },
    "bench": {
        "--geometry": ("geometry", True),
    },
    "setup": {
        "--force": ("force", True),
        "--chrome": ("chrome", "full"),
    },
    "doctor": {
        "--json": ("json", True),
    },
    "stats": {
        "--limit": ("limit", 25),
        "--json": ("json", True),
    },
    "update": {
        "--check": ("check", True),
    },
    "close": {
        "--session-id": ("session_id", "demo"),
    },
    "mcp": {
        "--cdp-url": ("cdp_url", "ws://127.0.0.1:9222/devtools/browser/x"),
        "--bidi-url": ("bidi_url", "ws://127.0.0.1:9223"),
        "--user-data-dir": ("user_data_dir", "/tmp/profile"),
        "--storage-state-root": ("storage_state_root", "/tmp/state"),
        "--file-root": ("file_root", "/tmp/files"),
    },
}

OPTION_CLASSES: Dict[str, Type[Any]] = {
    "open": OpenOptions,
    "act": ActOptions,
    "dump": DumpOptions,
    "bench": BenchOptions,
    "setup": SetupOptions,
    "doctor": DoctorOptions,
    "stats": StatsOptions,
    "update": UpdateOptions,
    "close": CloseOptions,
    "mcp": McpOptions,
}

# Fields a command needs before it can run at all.
REQUIRED_FIELDS: Dict[str, Dict[str, Any]] = {
    "act": {"session_id": "demo"},
    "close": {"session_id": "demo"},
    "update": {"check": True},
}

# Flags whose value is a free string, so a value with a space or a leading dash
# is a real test of the renderer rather than of an enum.
STRING_FLAGS: List[Tuple[str, str, str]] = [
    ("global", "--chrome-path", "chrome_path"),
    ("global", "--firefox-path", "firefox_path"),
    ("global", "--wss-ca-file", "wss_ca_file"),
    ("open", "--session-id", "session_id"),
    ("open", "--cdp-url", "cdp_url"),
    ("open", "--bidi-url", "bidi_url"),
    ("open", "--user-data-dir", "user_data_dir"),
    ("open", "--section", "section"),
    ("open", "--out", "out"),
    ("act", "--value", "value"),
    ("act", "--section", "section"),
    ("dump", "--section", "section"),
    ("dump", "--out", "out"),
    ("mcp", "--cdp-url", "cdp_url"),
    ("mcp", "--bidi-url", "bidi_url"),
    ("mcp", "--user-data-dir", "user_data_dir"),
    ("mcp", "--storage-state-root", "storage_state_root"),
    ("mcp", "--file-root", "file_root"),
]

# Integer-valued flags: a negative number must reach the binary as one argument.
INTEGER_FLAGS: List[Tuple[str, str, str]] = [
    ("open", "--max-depth", "max_depth"),
    ("open", "--target", "target"),
    ("open", "--auto-outline-tokens", "auto_outline_tokens"),
    ("dump", "--min-words", "min_words"),
    ("stats", "--limit", "limit"),
]

# Enum-valued flags, with the values the spec says the binary accepts.
ENUM_FLAGS: List[Tuple[str, str, str]] = [
    ("global", "--engine", "engine"),
    ("global", "--chrome-variant", "chrome_variant"),
    ("global", "--resource-policy", "resource_policy"),
    ("global", "--stealth-profile", "stealth_profile"),
    ("global", "--log-format", "log_format"),
    ("global", "--tree-format", "tree_format"),
    ("act", "--action", "action"),
    ("dump", "--format", "format"),
    ("setup", "--chrome", "chrome"),
]


def enum_values(flag: str) -> List[str]:
    """The values the spec records for one flag, from its own help text."""
    spec = load_spec()
    sources = [spec["global"]["flags"]]
    for entry in spec["commands"].values():
        sources.append(entry["flags"])
    for flags in sources:
        for record in flags:
            if record["name"] == flag and record["possible_values"]:
                return list(record["possible_values"])
    return []


REQUIRED_FLAGS = {"act:--session-id", "close:--session-id", "update:--check"}


def all_flag_cases() -> List[FlagCase]:
    """Every (command, flag) pair the typed API renders, global flags included."""
    cases: List[FlagCase] = []
    global_fields = {field for field, _ in GLOBAL_FLAGS.values()}
    for command in COMMAND_FLAGS:
        for flag, (field, value) in COMMAND_FLAGS[command].items():
            if field in global_fields:
                continue
            cases.append(
                FlagCase(command, flag, field, value, scope=command, required=f"{command}:{flag}" in REQUIRED_FLAGS)
            )
        for flag, (field, value) in GLOBAL_FLAGS.items():
            cases.append(FlagCase(command, flag, field, value, scope="global"))
    return cases


def build_options(command: str, overrides: Dict[str, Any]) -> Any:
    values = dict(REQUIRED_FIELDS.get(command, {}))
    values.update(overrides)
    return OPTION_CLASSES[command](**values)


def build_client(script: Path, env: Dict[str, str], global_overrides: Optional[Dict[str, Any]] = None) -> Flashbrowse:
    return Flashbrowse(FlashbrowseOptions(binary_path=str(script), env=env, **(global_overrides or {})))


def invoke(client: Flashbrowse, command: str, options: Any) -> Optional[subprocess.Popen[bytes]]:
    """Run one command through the client's typed method."""
    if command == "open":
        client.open("example.com", options)
    elif command == "act":
        client.act(7, options)
    elif command == "dump":
        client.dump("example.com", options)
    elif command == "bench":
        client.bench(["example.com"], options)
    elif command == "setup":
        client.setup(options)
    elif command == "doctor":
        client.doctor(options)
    elif command == "stats":
        client.stats(options)
    elif command == "update":
        client.update(options)
    elif command == "close":
        client.close(options)
    elif command == "mcp":
        child = client.start_mcp(options)
        child.wait(timeout=30)
        return child
    else:  # pragma: no cover - guarded by the table above
        raise AssertionError(f"no invocation for {command}")
    return None


def flags_in(argv: Sequence[str]) -> List[str]:
    return [argument.split("=", 1)[0] for argument in argv if argument.startswith("--")]
