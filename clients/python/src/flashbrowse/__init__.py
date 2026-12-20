"""Python client for the flashbrowse browser controller and MCP server.

    from flashbrowse import Flashbrowse, OpenOptions

    tree = Flashbrowse().open("example.com", OpenOptions(session_id="demo"))
    print(tree)

The package finds an installed `flashbrowse` binary, and when there is none it
downloads the pinned release for this platform, verifies its size and SHA-256
against `pins/native.json`, and keeps a verified copy in the user cache.
"""

from ._pin import NativeAsset, NativePin, load_pin
from ._version import __version__
from .client import Flashbrowse, native_pin
from .errors import (
    FlashbrowseBinaryError,
    FlashbrowseDependencyError,
    FlashbrowseError,
    FlashbrowseMcpError,
    FlashbrowseMcpTimeoutError,
    FlashbrowseOutputLimitError,
    FlashbrowseSessionError,
    FlashbrowseTimeoutError,
    FlashbrowseVerificationError,
)
from .mcp_client import MCPClient, SyncMCPClient
from .options import (
    ActOptions,
    BenchOptions,
    BrowserAction,
    BrowserEngine,
    ChromeVariant,
    CloseOptions,
    DoctorOptions,
    DumpFormat,
    DumpOptions,
    FlashbrowseOptions,
    GlobalOptions,
    LogFormat,
    McpClientOptions,
    McpOptions,
    OpenOptions,
    OutlineOptions,
    ResourcePolicy,
    RunOptions,
    SetupOptions,
    SpawnOptions,
    StatsOptions,
    StealthProfile,
    TreeFormat,
    TreeRenderOptions,
    UpdateOptions,
)

__all__ = [
    "ActOptions",
    "BenchOptions",
    "BrowserAction",
    "BrowserEngine",
    "ChromeVariant",
    "CloseOptions",
    "DoctorOptions",
    "DumpFormat",
    "DumpOptions",
    "Flashbrowse",
    "FlashbrowseBinaryError",
    "FlashbrowseDependencyError",
    "FlashbrowseError",
    "FlashbrowseMcpError",
    "FlashbrowseMcpTimeoutError",
    "FlashbrowseOptions",
    "FlashbrowseOutputLimitError",
    "FlashbrowseSessionError",
    "FlashbrowseTimeoutError",
    "FlashbrowseVerificationError",
    "GlobalOptions",
    "LogFormat",
    "MCPClient",
    "McpClientOptions",
    "McpOptions",
    "NativeAsset",
    "NativePin",
    "OpenOptions",
    "OutlineOptions",
    "ResourcePolicy",
    "RunOptions",
    "SetupOptions",
    "SpawnOptions",
    "StatsOptions",
    "StealthProfile",
    "SyncMCPClient",
    "TreeFormat",
    "TreeRenderOptions",
    "UpdateOptions",
    "__version__",
    "load_pin",
    "native_pin",
]
