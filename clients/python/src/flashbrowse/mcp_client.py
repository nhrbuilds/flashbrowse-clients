"""The blocking MCP client, and the async one it wraps.

MCP is an async protocol and the official SDK is async, so `MCPClient` here is
the async client: `await client.initialize()`, `await client.call_tool(...)`.
`SyncMCPClient` is the blocking mirror that `Flashbrowse.start_mcp_client()`
returns, so a plain script never has to write an event loop.

One thread owns the loop, the transport and the session, and every call is
handed to that thread's queue. Entering and leaving the SDK's async context
managers therefore always happens on the task that created them, and a closed
client stays closed: starting a new session means a new client.
"""

from __future__ import annotations

import asyncio
import concurrent.futures
import threading
from typing import Any, Callable, Dict, Mapping, Optional, Sequence, Set

from ._mcp import MCPClient, McpClientOptions, require_mcp
from .errors import FlashbrowseDependencyError, FlashbrowseMcpError

_Operation = Callable[[MCPClient], Any]
_SENTINEL = object()

START_BUDGET_SECONDS = 30.0


class SyncMCPClient:
    """A blocking MCP client over one flashbrowse server process."""

    def __init__(
        self,
        command: str,
        args: Sequence[str] = (),
        *,
        env: Optional[Mapping[str, str]] = None,
        cwd: Optional[str] = None,
        options: Optional[McpClientOptions] = None,
    ) -> None:
        require_mcp()
        self.options = options or McpClientOptions()
        self._command = command
        self._args = list(args)
        self._env = env
        self._cwd = cwd
        self._queue: Optional["asyncio.Queue[Any]"] = None
        self._loop: Optional[asyncio.AbstractEventLoop] = None
        self._ready = threading.Event()
        self._start_error: Optional[BaseException] = None
        self._initialize_result: Optional[Any] = None
        self._thread: Optional[threading.Thread] = None
        self._closed = False
        self._client: Optional[MCPClient] = None

    # -- lifecycle --------------------------------------------------------
    def start(self) -> "SyncMCPClient":
        """Start the worker thread and the server process, and return this client."""
        if self._closed:
            raise FlashbrowseMcpError("The MCP client is closed; create a new client to start another session.")
        if self._thread is not None:
            return self
        self._thread = threading.Thread(target=self._run, name="flashbrowse-mcp", daemon=True)
        self._thread.start()
        budget = self.options.initialize_timeout + self.options.shutdown_timeout + START_BUDGET_SECONDS
        if not self._ready.wait(timeout=budget):
            raise FlashbrowseMcpError("The MCP client did not start within its time budget.")
        if self._start_error is not None:
            error = self._start_error
            if isinstance(error, FlashbrowseMcpError):
                raise error
            raise FlashbrowseMcpError(f"The MCP server could not be started: {error}") from error
        return self

    def __enter__(self) -> "SyncMCPClient":
        """Start the client and return it for a `with` block."""
        return self.start()

    def __exit__(self, *_: Any) -> None:
        """Close the client when a `with` block ends."""
        self.close()

    def close(self) -> None:
        """Stop the server and the worker thread, repeating safely."""
        if self._closed:
            return
        self._closed = True
        thread, self._thread = self._thread, None
        if thread is None:
            return
        self._stop()
        thread.join(timeout=self.options.shutdown_timeout + 10.0)

    def _stop(self) -> None:
        loop, queue = self._loop, self._queue
        if loop is None or queue is None or loop.is_closed():
            return
        try:
            loop.call_soon_threadsafe(queue.put_nowait, _SENTINEL)
        except RuntimeError:
            pass

    @property
    def closed(self) -> bool:
        """Whether this client has been closed."""
        return self._closed

    # -- protocol ---------------------------------------------------------
    def initialize(self) -> Any:
        """The initialize result this client negotiated when it started."""
        self.start()
        if self._initialize_result is None:
            raise FlashbrowseMcpError("The MCP client has no initialize result.")
        return self._initialize_result

    @property
    def negotiated_protocol_version(self) -> Optional[str]:
        """The protocol revision the server negotiated, or None before initialize."""
        return None if self._initialize_result is None else str(self._initialize_result.protocol_version)

    @property
    def server_info(self) -> Optional[Any]:
        """The server's implementation record, or None before initialize."""
        return None if self._initialize_result is None else self._initialize_result.server_info

    def list_tools(self, cursor: Optional[str] = None, *, timeout: Optional[float] = None) -> Any:
        """List the server's tools, following nextCursor, and block until the page arrives."""
        return self._submit(lambda client: client.list_tools(cursor, timeout=timeout))

    def call_tool(
        self, name: str, arguments: Optional[Dict[str, Any]] = None, *, timeout: Optional[float] = None
    ) -> Any:
        """Call one tool and return the server's result unchanged."""
        return self._submit(lambda client: client.call_tool(name, arguments, timeout=timeout))

    def notify(self, method: str, params: Optional[Dict[str, Any]] = None) -> None:
        """Send a JSON-RPC notification with an arbitrary method name."""
        self._submit(lambda client: client.notify(method, params))

    # -- worker -----------------------------------------------------------
    def _run(self) -> None:
        loop = asyncio.new_event_loop()
        asyncio.set_event_loop(loop)
        try:
            loop.run_until_complete(self._supervise())
        finally:
            try:
                loop.run_until_complete(loop.shutdown_asyncgens())
                # Let the subprocess transports finish closing before the loop
                # goes away; closing first leaves unraisable errors behind.
                loop.run_until_complete(asyncio.sleep(0.05))
            except (RuntimeError, asyncio.CancelledError):
                pass
            finally:
                asyncio.set_event_loop(None)
                loop.close()

    async def _supervise(self) -> None:
        self._loop = asyncio.get_running_loop()
        self._queue = asyncio.Queue()
        client: Optional[MCPClient] = None
        try:
            client = MCPClient(
                self._command,
                self._args,
                env=self._env,
                cwd=self._cwd,
                options=self.options,
            )
            await client.start()
            self._client = client
            self._initialize_result = await client.initialize()
        except BaseException as error:  # noqa: BLE001 - reported to the caller
            self._start_error = error
            if client is not None:
                try:
                    await client.close()
                except BaseException:
                    pass
            self._ready.set()
            return

        assert self._queue is not None
        self._ready.set()
        running: Set[Any] = set()
        try:
            while True:
                item = await self._queue.get()
                if item is _SENTINEL:
                    break
                operation, future = item
                task = asyncio.ensure_future(self._deliver(operation, future, client))
                running.add(task)
                task.add_done_callback(running.discard)
        finally:
            for task in list(running):
                task.cancel()
            await client.close()
            self._client = None

    async def _deliver(
        self, operation: _Operation, future: "concurrent.futures.Future[Any]", client: MCPClient
    ) -> None:
        try:
            result = await operation(client)
        except BaseException as error:  # noqa: BLE001 - handed to the caller
            if not future.cancelled():
                future.set_exception(error)
            return
        if not future.cancelled():
            future.set_result(result)

    def _submit(self, operation: _Operation) -> Any:
        self.start()
        if self._closed:
            raise FlashbrowseMcpError("The MCP client is closed.")
        loop, queue = self._loop, self._queue
        if loop is None or queue is None or loop.is_closed():
            raise FlashbrowseMcpError("The MCP client is closed.")
        future: "concurrent.futures.Future[Any]" = concurrent.futures.Future()
        try:
            loop.call_soon_threadsafe(queue.put_nowait, (operation, future))
        except RuntimeError as error:
            raise FlashbrowseMcpError("The MCP client is closed.") from error
        return future.result()


def client_for(
    command: str,
    args: Sequence[str],
    *,
    env: Optional[Mapping[str, str]] = None,
    cwd: Optional[str] = None,
    options: Optional[McpClientOptions] = None,
) -> SyncMCPClient:
    return SyncMCPClient(command, args, env=env, cwd=cwd, options=options).start()


__all__ = ["MCPClient", "SyncMCPClient", "McpClientOptions", "client_for", "FlashbrowseDependencyError"]
