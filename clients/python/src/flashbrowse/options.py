"""Typed options for every flag the wrapper drives.

The names are the camelCase ones from the npm wrapper, spelled in snake_case,
so a caller moving between the two clients keeps the same mental model. The
allowed values match what the binary accepts; `tests/test_flag_parity.py`
compares each tuple here with the binary's own `--help` output.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Dict, Literal, Mapping, Optional, Tuple

BrowserEngine = Literal["chrome", "chromium", "firefox"]
ResourcePolicy = Literal["agent-default", "text-only", "full-render"]
StealthProfile = Literal["host-native", "windows"]
LogFormat = Literal["text", "json"]
ChromeVariant = Literal["shell", "full"]
DumpFormat = Literal["markdown", "axtree", "axtree-nested", "raw", "fidelity"]
TreeFormat = Literal["text", "compact"]
BrowserAction = Literal[
    "click",
    "tap",
    "double_click",
    "right_click",
    "drag_and_drop",
    "fill",
    "hover",
    "press_key",
    "scroll",
    "select",
    "upload",
]

ENGINES: Tuple[BrowserEngine, ...] = ("chrome", "chromium", "firefox")
RESOURCE_POLICIES: Tuple[ResourcePolicy, ...] = ("agent-default", "text-only", "full-render")
STEALTH_PROFILES: Tuple[StealthProfile, ...] = ("host-native", "windows")
LOG_FORMATS: Tuple[LogFormat, ...] = ("text", "json")
CHROME_VARIANTS: Tuple[ChromeVariant, ...] = ("shell", "full")
DUMP_FORMATS: Tuple[DumpFormat, ...] = ("markdown", "axtree", "axtree-nested", "raw", "fidelity")
TREE_FORMATS: Tuple[TreeFormat, ...] = ("text", "compact")
BROWSER_ACTIONS: Tuple[BrowserAction, ...] = (
    "click",
    "tap",
    "double_click",
    "right_click",
    "drag_and_drop",
    "fill",
    "hover",
    "press_key",
    "scroll",
    "select",
    "upload",
)


@dataclass
class GlobalOptions:
    """Process-wide flags, applied to every command this client runs."""

    engine: Optional[BrowserEngine] = None
    chrome_path: Optional[str] = None
    firefox_path: Optional[str] = None
    chrome_variant: Optional[ChromeVariant] = None
    wss_ca_file: Optional[str] = None
    wss_insecure: Optional[bool] = None
    text_only: Optional[bool] = None
    full_render: Optional[bool] = None
    resource_policy: Optional[ResourcePolicy] = None
    stealth_profile: Optional[StealthProfile] = None
    no_sandbox: Optional[bool] = None
    allow_file: Optional[bool] = None
    allow_link_local: Optional[bool] = None
    tree_format: Optional[TreeFormat] = None
    verbose: Optional[bool] = None
    log_format: Optional[LogFormat] = None


@dataclass
class FlashbrowseOptions(GlobalOptions):
    """Executable, process, and global configuration for a client."""

    binary_path: Optional[str] = None
    cwd: Optional[str] = None
    env: Optional[Mapping[str, str]] = None
    cache_dir: Optional[str] = None
    download_base_url: Optional[str] = None
    download_timeout: float = 120.0


@dataclass
class RunOptions:
    """Per-command process settings. No timeout is applied unless one is set."""

    cwd: Optional[str] = None
    env: Optional[Mapping[str, str]] = None
    timeout: Optional[float] = None
    max_output_bytes: int = 64 * 1024 * 1024


@dataclass
class SpawnOptions(RunOptions):
    """Options for a raw child process."""

    stdin: bool = True
    stdout: bool = True
    stderr: bool = True
    inherit: bool = False


@dataclass
class OutlineOptions:
    """The opt-in structural outline that tree-returning commands render."""

    outline: bool = False
    auto_outline_tokens: Optional[int] = None
    section: Optional[str] = None
    page: Optional[int] = None


@dataclass
class TreeRenderOptions(OutlineOptions):
    """The flags that shape the tree `open` and `dump` render."""

    geometry: bool = False
    max_depth: Optional[int] = None
    target: Optional[int] = None
    out: Optional[str] = None


@dataclass
class OpenOptions(RunOptions, TreeRenderOptions):
    """Options for `open`: a page, a session, and the tree it renders."""
    session_id: Optional[str] = None
    cdp_url: Optional[str] = None
    bidi_url: Optional[str] = None
    user_data_dir: Optional[str] = None


@dataclass
class ActOptions(RunOptions, OutlineOptions):
    """Options for `act`: one action id in an open session, with its value."""
    session_id: str = ""
    action: Optional[BrowserAction] = None
    value: Optional[str] = None


@dataclass
class DumpOptions(RunOptions, TreeRenderOptions):
    """Options for `dump`: the output format and the extraction limits."""
    format: Optional[DumpFormat] = None
    no_prune: bool = False
    strict: bool = False
    min_words: Optional[int] = None


@dataclass
class BenchOptions(RunOptions):
    """Options for `bench`: the token and latency benchmark."""
    geometry: bool = False


@dataclass
class SetupOptions(RunOptions):
    """Options for `setup`: the managed Chrome for Testing install."""
    force: bool = False
    chrome: Optional[ChromeVariant] = None


@dataclass
class DoctorOptions(RunOptions):
    """Options for `doctor`: the environment diagnosis."""
    json: bool = False


@dataclass
class StatsOptions(RunOptions):
    """Options for `stats`: the recorded metrics."""
    limit: Optional[int] = None
    json: bool = False


@dataclass
class UpdateOptions(RunOptions):
    """Options for `update`: the release channel check."""
    check: bool = False


@dataclass
class CloseOptions(RunOptions):
    """Options for `close`: the session id to end."""
    session_id: str = ""


@dataclass
class McpOptions(RunOptions):
    """Options for the MCP server `start_mcp` starts."""
    cdp_url: Optional[str] = None
    bidi_url: Optional[str] = None
    user_data_dir: Optional[str] = None
    storage_state_root: Optional[str] = None
    file_root: Optional[str] = None


@dataclass
class McpClientOptions:
    """Timeouts and framing limits for a managed MCP client."""

    request_timeout: float = 125.0
    initialize_timeout: float = 20.0
    shutdown_timeout: float = 5.0
    max_line_bytes: int = 1024 * 1024
    max_response_line_bytes: int = 64 * 1024 * 1024
    client_name: str = "flashbrowse-py"
    client_version: str = ""
    extra: Dict[str, str] = field(default_factory=dict)
