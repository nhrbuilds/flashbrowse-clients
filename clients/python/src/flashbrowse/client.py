"""The typed client for the flashbrowse command line interface.

Every method renders the arguments the native CLI documents and runs them, the
same way the npm wrapper does: `spawn` hands back the child process, `run`
returns stdout untouched, and the typed methods (`open`, `act`, `dump`, ...)
build the flags their options name. A `--session-id` is also tracked here, so
two opens of one id in one program cannot both claim it.
"""

from __future__ import annotations

import subprocess
from typing import Any, Mapping, Optional, Sequence

from . import _session
from ._args import command_args, require_choice, tree_args
from ._resolver import BinaryResolver, environment
from ._runner import ProcessRunner
from .errors import FlashbrowseError, FlashbrowseSessionError
from .mcp_client import MCPClient, SyncMCPClient
from .options import (
    BROWSER_ACTIONS,
    CHROME_VARIANTS,
    DUMP_FORMATS,
    ActOptions,
    BenchOptions,
    CloseOptions,
    DoctorOptions,
    DumpOptions,
    FlashbrowseOptions,
    McpClientOptions,
    McpOptions,
    OpenOptions,
    RunOptions,
    SetupOptions,
    SpawnOptions,
    StatsOptions,
    UpdateOptions,
)

UPDATE_HINT = (
    "Update a pip-managed install with `pip install --upgrade flashbrowse`. "
    "Use update(check=True) to check the native release channel."
)


class Flashbrowse:
    """Runs the flashbrowse CLI for one binary, environment, and directory."""

    def __init__(self, options: Optional[FlashbrowseOptions] = None) -> None:
        self.options = options or FlashbrowseOptions()
        self.resolver = BinaryResolver(self.options)
        self.runner = ProcessRunner(self.options, self.resolver)

    # -- executable -------------------------------------------------------
    def resolve_binary(self) -> str:
        """The executable this client runs, downloading the pin when needed."""
        return self.resolver.resolve()

    def ensure_binary(self) -> str:
        """Download and verify the pinned binary for this platform, then return it."""
        return str(self.resolver.install())

    @property
    def native_version(self) -> str:
        """The native release this package is pinned to."""
        return self.resolver.pin.version

    # -- raw process ------------------------------------------------------
    def spawn(self, args: Sequence[str] = (), options: Optional[SpawnOptions] = None) -> subprocess.Popen[bytes]:
        """Start a CLI command and return its child process."""
        return self.runner.spawn(list(args), options or SpawnOptions())

    def run(self, args: Sequence[str] = (), options: Optional[RunOptions] = None) -> str:
        """Run a CLI command and return stdout without trimming or parsing it."""
        return self.runner.run(list(args), options or RunOptions())

    # -- typed commands ---------------------------------------------------
    def open(self, url: str, options: Optional[OpenOptions] = None) -> str:
        """Open a URL and return the rendered accessibility tree."""
        settings = options or OpenOptions()
        env = environment(self.options.env, settings.env)
        session_path = _session.persistent_session_path(settings.session_id, env) if settings.session_id else None
        existing = _session.reservation(session_path) if session_path else None
        if session_path is not None:
            if existing == "opening":
                raise FlashbrowseSessionError(f"Session '{settings.session_id}' is already opening in this process.")
            _session.reserve(session_path, "opening")

        args = command_args(
            "open",
            (
                ("--session-id", settings.session_id),
                ("--cdp-url", settings.cdp_url),
                ("--bidi-url", settings.bidi_url),
                ("--user-data-dir", settings.user_data_dir),
            ),
        )
        args[1:1] = [url]
        args.extend(tree_args(settings))
        if session_path is None:
            return self._run(args, settings)

        try:
            lock = _session.acquire_session_lock(session_path)
        except BaseException:
            _session.release_reservation(session_path)
            raise
        try:
            try:
                # The native `open` refuses only while the recorded browser is
                # alive and is still that browser, and drops a record whose
                # browser is gone. Mirror that, or a killed browser would wedge
                # its id forever.
                record = _session.read_session_record(session_path)
                if record is not None and _session.session_record_is_live(record):
                    message = (
                        f"Session '{settings.session_id}' is already open in this process."
                        if existing == "open"
                        else f"Session '{settings.session_id}' already exists. Close it before opening it again."
                    )
                    if existing == "open":
                        _session.reserve(session_path, "open")
                    else:
                        _session.release_reservation(session_path)
                    raise FlashbrowseSessionError(message)
            except BaseException:
                if existing == "open":
                    _session.reserve(session_path, "open")
                else:
                    _session.release_reservation(session_path)
                lock.release()
                raise

            try:
                output = self._run(args, settings)
            except BaseException:
                try:
                    # Close the attached tab first, while the endpoint still
                    # answers, then remove the record. Both are best effort:
                    # the error being reported is the one that failed the open.
                    try:
                        _session.close_attached_target(session_path, timeout=1.0)
                    except FlashbrowseSessionError:
                        pass
                    try:
                        self._run(
                            command_args("close", (("--session-id", settings.session_id),)),
                            RunOptions(cwd=settings.cwd, env=settings.env, timeout=1.0, max_output_bytes=4096),
                        )
                    except FlashbrowseError:
                        pass
                finally:
                    if _session.session_file_exists(session_path):
                        _session.reserve(session_path, "open")
                    else:
                        _session.release_reservation(session_path)
                raise
            _session.reserve(session_path, "open")
            return output
        finally:
            lock.release()

    def act(self, action_id: int, options: Optional[ActOptions] = None) -> str:
        """Perform one action in a persistent session and return the refreshed tree."""
        settings = options or ActOptions()
        if not settings.session_id:
            raise ValueError("act requires a session_id.")
        require_choice("action", settings.action, BROWSER_ACTIONS)
        args = command_args(
            "act",
            (
                ("--session-id", settings.session_id),
                ("--action", settings.action),
                ("--value", settings.value),
                (
                    "--auto-outline-tokens",
                    None if settings.auto_outline_tokens is None else str(settings.auto_outline_tokens),
                ),
                ("--section", settings.section),
                ("--page", None if settings.page is None else str(settings.page)),
            ),
        )
        args.insert(1, str(action_id))
        if settings.outline:
            args.append("--outline")
        return self._run(args, settings)

    def dump(self, url: str, options: Optional[DumpOptions] = None) -> str:
        """Extract one of the CLI's supported representations for a URL."""
        settings = options or DumpOptions()
        require_choice("format", settings.format, DUMP_FORMATS)
        args = command_args(
            "dump",
            (
                ("--format", settings.format),
                ("--min-words", None if settings.min_words is None else str(settings.min_words)),
            ),
        )
        if settings.no_prune:
            args.append("--no-prune")
        if settings.strict:
            args.append("--strict")
        args.extend(tree_args(settings))
        args[1:1] = [url]
        return self._run(args, settings)

    def bench(self, urls: Sequence[str] = (), options: Optional[BenchOptions] = None) -> str:
        """Run the token and latency benchmark."""
        settings = options or BenchOptions()
        args = ["bench", *urls]
        if settings.geometry:
            args.append("--geometry")
        return self._run(args, settings)

    def setup(self, options: Optional[SetupOptions] = None) -> str:
        """Download a managed Chrome for Testing."""
        settings = options or SetupOptions()
        require_choice("chrome", settings.chrome, CHROME_VARIANTS)
        args = command_args("setup", (("--chrome", settings.chrome),))
        if settings.force:
            args.append("--force")
        return self._run(args, settings)

    def doctor(self, options: Optional[DoctorOptions] = None) -> str:
        """Diagnose the environment."""
        settings = options or DoctorOptions()
        args = ["doctor"]
        if settings.json:
            args.append("--json")
        return self._run(args, settings)

    def stats(self, options: Optional[StatsOptions] = None) -> str:
        """Read the aggregated metrics."""
        settings = options or StatsOptions()
        args = command_args("stats", (("--limit", None if settings.limit is None else str(settings.limit)),))
        if settings.json:
            args.append("--json")
        return self._run(args, settings)

    def update(self, options: Optional[UpdateOptions] = None) -> str:
        """Check the native release channel.

        A pip-managed install owns the binary, so a self update would replace it
        with a copy pip does not know about. Only the check is forwarded.
        """
        settings = options or UpdateOptions()
        if not settings.check:
            raise FlashbrowseError(
                UPDATE_HINT,
                command=("update",),
                binary_path=self.options.binary_path or "flashbrowse",
            )
        return self._run(["update", "--check"], settings)

    def close(self, options: Optional[CloseOptions] = None) -> str:
        """Stop a persistent `--session-id` browser."""
        settings = options or CloseOptions()
        if not settings.session_id:
            raise ValueError("close requires a session_id.")
        env = environment(self.options.env, settings.env)
        session_path = _session.persistent_session_path(settings.session_id, env)
        args = command_args("close", (("--session-id", settings.session_id),))
        if session_path is None:
            return self._run(args, settings)

        previous = _session.reservation(session_path)
        if previous == "opening":
            raise FlashbrowseSessionError(f"Session '{settings.session_id}' is opening or closing in this process.")
        _session.reserve(session_path, "opening")
        try:
            lock = _session.acquire_session_lock(session_path)
        except BaseException:
            # A lock another process holds is a refusal, not a wedge: put the
            # reservation back exactly as it was before this call claimed it.
            if previous is None:
                _session.release_reservation(session_path)
            else:
                _session.reserve(session_path, previous)
            raise
        target_failure: Optional[FlashbrowseSessionError] = None
        try:
            try:
                _session.close_attached_target(session_path)
            except FlashbrowseSessionError as error:
                target_failure = error
            output = self._run(args, settings)
            if target_failure is not None:
                raise target_failure
            return output
        finally:
            if _session.session_file_exists(session_path):
                _session.reserve(session_path, "open")
            else:
                _session.release_reservation(session_path)
            lock.release()

    # -- MCP --------------------------------------------------------------
    def start_mcp(
        self,
        options: Optional[McpOptions] = None,
        spawn_options: Optional[SpawnOptions] = None,
    ) -> subprocess.Popen[bytes]:
        """Start the MCP server with piped stdio."""
        settings = options or McpOptions()
        args = command_args(
            "mcp",
            (
                ("--cdp-url", settings.cdp_url),
                ("--bidi-url", settings.bidi_url),
                ("--user-data-dir", settings.user_data_dir),
                ("--storage-state-root", settings.storage_state_root),
                ("--file-root", settings.file_root),
            ),
        )
        spawn = spawn_options or SpawnOptions()
        merged = SpawnOptions(
            cwd=spawn.cwd or settings.cwd,
            env=spawn.env or settings.env,
            timeout=spawn.timeout,
            max_output_bytes=spawn.max_output_bytes,
            stdin=True,
            stdout=True,
            stderr=True,
            inherit=spawn.inherit,
        )
        return self.runner.spawn(args, merged)

    def start_mcp_client(
        self,
        options: Optional[McpOptions] = None,
        client_options: Optional[McpClientOptions] = None,
        *,
        spawn_options: Optional[SpawnOptions] = None,
    ) -> SyncMCPClient:
        """Start one MCP server and return an initialized blocking client."""
        settings = options or McpOptions()
        spawn = spawn_options or SpawnOptions()
        args = command_args(
            "mcp",
            (
                ("--cdp-url", settings.cdp_url),
                ("--bidi-url", settings.bidi_url),
                ("--user-data-dir", settings.user_data_dir),
                ("--storage-state-root", settings.storage_state_root),
                ("--file-root", settings.file_root),
            ),
        )
        argv = self.runner.argv(args)
        env = environment(self.options.env, spawn.env or settings.env)
        executable = self.resolver.resolve()
        return SyncMCPClient(
            executable,
            argv,
            env=env,
            cwd=spawn.cwd or settings.cwd or self.options.cwd,
            options=client_options,
        ).start()

    async def start_mcp_client_async(
        self,
        options: Optional[McpOptions] = None,
        client_options: Optional[McpClientOptions] = None,
        *,
        spawn_options: Optional[SpawnOptions] = None,
    ) -> MCPClient:
        """Start one MCP server and return an initialized async client."""
        settings = options or McpOptions()
        spawn = spawn_options or SpawnOptions()
        args = command_args(
            "mcp",
            (
                ("--cdp-url", settings.cdp_url),
                ("--bidi-url", settings.bidi_url),
                ("--user-data-dir", settings.user_data_dir),
                ("--storage-state-root", settings.storage_state_root),
                ("--file-root", settings.file_root),
            ),
        )
        argv = self.runner.argv(args)
        env = environment(self.options.env, spawn.env or settings.env)
        executable = self.resolver.resolve()
        client = MCPClient(
            executable,
            argv,
            env=env,
            cwd=spawn.cwd or settings.cwd or self.options.cwd,
            options=client_options,
        )
        await client.start()
        try:
            await client.initialize()
        except BaseException:
            await client.close()
            raise
        return client

    # -- helpers ----------------------------------------------------------
    def _run(self, args: Sequence[str], options: RunOptions) -> str:
        return self.runner.run(list(args), options)


def native_pin() -> Mapping[str, Any]:
    """The pinned native release, as the repository records it."""
    from ._pin import load_pin

    pin = load_pin()
    return {
        "tag": pin.tag,
        "version": pin.version,
        "commit": pin.commit,
        "release_url": pin.release_url,
        "assets": [
            {"name": asset.name, "os": asset.os_name, "arch": asset.arch, "sha256": asset.sha256}
            for asset in pin.assets
        ],
    }

