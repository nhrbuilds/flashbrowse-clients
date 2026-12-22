"""An MCP stdio transport and client built on the official Python MCP SDK.

The SDK owns the protocol: `ClientSession` performs the initialize handshake,
negotiates the revision the server supports, encodes requests, and parses
results into the SDK's typed models. This module adds the three things a
wrapper needs on top of it, because the SDK's own stdio transport leaves them
to the caller: a byte limit on every line it accepts, the tail of the server's
stderr for error reporting, and a shutdown that is bounded and predictable.
"""

from __future__ import annotations

import json
import subprocess
from contextlib import asynccontextmanager
from typing import Any, AsyncIterator, Dict, List, Mapping, Optional, Sequence, Set, Tuple, cast

from ._platform import PLATFORM
from .errors import FlashbrowseDependencyError, FlashbrowseMcpError, FlashbrowseMcpTimeoutError
from .options import McpClientOptions

try:  # pragma: no cover - a failed import is reported when a client is built
    import anyio
    import anyio.abc
    import mcp.types as types
    from mcp.client.session import ClientSession
    from mcp.shared.message import SessionMessage

    MCP_AVAILABLE = True
    IMPORT_ERROR: Optional[BaseException] = None
except BaseException as error:  # noqa: BLE001 - re-raised as FlashbrowseDependencyError
    MCP_AVAILABLE = False
    IMPORT_ERROR = error
    anyio = None  # type: ignore[assignment]
    types = None  # type: ignore[assignment]
    ClientSession = None  # type: ignore[misc,assignment]
    SessionMessage = None  # type: ignore[misc,assignment]

MAX_STDERR_EXCERPT = 4000
PROCESS_TERMINATION_GRACE_SECONDS = 0.25
WRITER_FLUSH_SECONDS = 2.0


def require_mcp() -> None:
    """Raise a dependency error that names what is missing and why."""
    if MCP_AVAILABLE:
        return
    reason = f"{IMPORT_ERROR}" if IMPORT_ERROR is not None else "the package is not installed"
    raise FlashbrowseDependencyError(
        "The MCP client needs the official Python MCP SDK, which this package installs on Python 3.10 or newer. "
        f"Reinstall the package. Import error: {reason}"
    )


class FrameError(Exception):
    """A framing failure, delivered to the session as the value of a bad frame."""

    def __init__(self, error: FlashbrowseMcpError) -> None:
        super().__init__(str(error))
        self.error = error


def _parse_message(line: str) -> Any:
    adapter = getattr(types, "jsonrpc_message_adapter", None)
    if adapter is not None:
        return adapter.validate_json(line, by_name=False)
    from pydantic import TypeAdapter

    return TypeAdapter(types.JSONRPCMessage).validate_json(line)


def _too_long(side: str, limit: int) -> str:
    return f"MCP {side} message exceeds the {limit} byte line limit."


def _encoded(session_message: Any) -> bytes:
    """One framed outbound line, exactly as it goes on the wire."""
    payload: str = session_message.message.model_dump_json(by_alias=True, exclude_unset=True)
    return (payload + "\n").encode("utf-8")


class BoundedWriteStream:
    """A write stream that refuses an oversized request in the caller's own stack.

    The SDK writes every request through the stream this client hands it, so a
    message past the cap raises here, in the call that built it, rather than
    being dropped by the reader task: a dropped write leaves the caller waiting
    for a response that was never asked for, which is reported as a request
    timeout on a healthy server.
    """

    def __init__(self, stream: Any, limit: int, stderr: Any) -> None:
        self._stream = stream
        self.limit = limit
        self._stderr = stderr

    def __getattr__(self, name: str) -> Any:
        return getattr(self._stream, name)

    async def __aenter__(self) -> "BoundedWriteStream":
        await self._stream.__aenter__()
        return self

    async def __aexit__(self, *exc: Any) -> Any:
        result: Any = await self._stream.__aexit__(*exc)
        return result

    async def send(self, session_message: Any) -> None:
        size = len(_encoded(session_message))
        if size > self.limit:
            raise FlashbrowseMcpError(
                f"MCP request message of {size} bytes exceeds the {self.limit} byte line limit.",
                stderr=self._stderr(),
            )
        await self._stream.send(session_message)


class StdioTransport:
    """Spawns one MCP server and frames its JSON-RPC over stdin/stdout.

    `max_response_line_bytes` bounds what the server may send; the request side
    is bounded by `BoundedWriteStream`, which runs in the caller's task.
    """

    def __init__(
        self,
        command: str,
        args: Sequence[str] = (),
        *,
        env: Optional[Mapping[str, str]] = None,
        cwd: Optional[str] = None,
        max_response_line_bytes: int = 64 * 1024 * 1024,
        shutdown_timeout: float = 5.0,
    ) -> None:
        self.command = command
        self.args = list(args)
        self.env = dict(env) if env is not None else None
        self.cwd = cwd
        self.max_response_line_bytes = max_response_line_bytes
        self.shutdown_timeout = shutdown_timeout
        self.error: Optional[FlashbrowseMcpError] = None
        self._stderr_chunks: List[str] = []
        self._stderr_size = 0
        self.process: Optional[Any] = None

    # -- observability ----------------------------------------------------
    @property
    def stderr_tail(self) -> str:
        return "".join(self._stderr_chunks)[-MAX_STDERR_EXCERPT:]

    def _record_stderr(self, text: str) -> None:
        if not text:
            return
        self._stderr_chunks.append(text)
        self._stderr_size += len(text)
        while self._stderr_size > MAX_STDERR_EXCERPT * 2 and len(self._stderr_chunks) > 1:
            self._stderr_size -= len(self._stderr_chunks.pop(0))

    def _fail(self, message: str) -> FrameError:
        error = FlashbrowseMcpError(message, stderr=self.stderr_tail, command=[self.command, *self.args])
        if self.error is None:
            self.error = error
        return FrameError(error)

    # -- lifecycle --------------------------------------------------------
    @asynccontextmanager
    async def open(self) -> AsyncIterator[Tuple[Any, Any]]:
        require_mcp()
        read_writer, read_stream = anyio.create_memory_object_stream[Any](0)
        write_stream, write_reader = anyio.create_memory_object_stream[Any](0)
        try:
            process = await anyio.open_process([self.command, *self.args], env=self.env, cwd=self.cwd)
        except OSError as error:
            raise FlashbrowseMcpError(
                f"Could not start the MCP server {self.command}: {error}", command=[self.command, *self.args]
            ) from error
        self.process = process
        writer_done = anyio.Event()
        async with anyio.create_task_group() as group:
            group.start_soon(self._read_stdout, process, read_writer)
            group.start_soon(self._write_stdin, process, write_reader, writer_done)
            group.start_soon(self._read_stderr, process)
            try:
                yield read_stream, write_stream
            finally:
                with anyio.CancelScope(shield=True):
                    await self._shutdown(process, write_stream, read_stream, writer_done)
                group.cancel_scope.cancel()

    async def _read_stdout(self, process: Any, sink: Any) -> None:
        pending = bytearray()
        async with sink:
            while True:
                try:
                    chunk = await process.stdout.receive()
                except (anyio.EndOfStream, anyio.ClosedResourceError, anyio.BrokenResourceError, OSError):
                    break
                pending.extend(chunk)
                while True:
                    newline = pending.find(b"\n")
                    if newline < 0:
                        if len(pending) > self.max_response_line_bytes:
                            await sink.send(self._fail(_too_long("server", self.max_response_line_bytes)))
                            return
                        break
                    raw = bytes(pending[:newline])
                    del pending[: newline + 1]
                    if raw.endswith(b"\r"):
                        raw = raw[:-1]
                    if not raw:
                        await sink.send(self._fail("MCP server emitted an empty protocol line."))
                        return
                    if len(raw) > self.max_response_line_bytes:
                        await sink.send(self._fail(_too_long("server", self.max_response_line_bytes)))
                        return
                    try:
                        text = raw.decode("utf-8", "strict")
                    except UnicodeDecodeError:
                        await sink.send(self._fail("MCP server emitted bytes that are not valid UTF-8."))
                        return
                    try:
                        payload = json.loads(text)
                    except ValueError:
                        await sink.send(self._fail("MCP server emitted invalid JSON on stdout."))
                        return
                    if not isinstance(payload, dict):
                        await sink.send(
                            self._fail("MCP server emitted a JSON value that is not a JSON-RPC message object.")
                        )
                        return
                    try:
                        message = _parse_message(text)
                    except ValueError:
                        await sink.send(
                            self._fail("MCP server emitted a JSON object that is not a JSON-RPC message.")
                        )
                        return
                    await sink.send(SessionMessage(message))
            if pending:
                await sink.send(self._fail("MCP server ended stdout with an incomplete protocol line."))

    async def _write_stdin(self, process: Any, source: Any, done: Any) -> None:
        # `BoundedWriteStream` has already refused anything past the request
        # cap, in the call that built it, so this only frames and forwards.
        try:
            async with source:
                async for session_message in source:
                    await process.stdin.send(_encoded(session_message))
        except (anyio.ClosedResourceError, anyio.BrokenResourceError, OSError):
            pass
        finally:
            done.set()

    async def _read_stderr(self, process: Any) -> None:
        try:
            async for chunk in process.stderr:
                self._record_stderr(chunk.decode("utf-8", "replace"))
        except (anyio.EndOfStream, anyio.ClosedResourceError, anyio.BrokenResourceError, OSError):
            pass

    async def _shutdown(self, process: Any, write_stream: Any, read_stream: Any, writer_done: Any) -> None:
        try:
            await write_stream.aclose()
        except (anyio.ClosedResourceError, anyio.BrokenResourceError):
            pass
        with anyio.move_on_after(WRITER_FLUSH_SECONDS):
            await writer_done.wait()
        try:
            await process.stdin.aclose()
        except (anyio.ClosedResourceError, anyio.BrokenResourceError, OSError):
            pass
        exited = False
        with anyio.move_on_after(self.shutdown_timeout):
            await process.wait()
            exited = True
        if not exited:
            self._terminate(process, force=False)
            with anyio.move_on_after(PROCESS_TERMINATION_GRACE_SECONDS * 4):
                await process.wait()
                exited = True
        if not exited:
            self._terminate(process, force=True)
            with anyio.move_on_after(PROCESS_TERMINATION_GRACE_SECONDS * 4):
                await process.wait()
        # Releasing the child's transport is what keeps its pipes from being
        # finalised after the event loop is gone, which asyncio reports as an
        # unraisable error rather than as a failure here.
        try:
            await process.aclose()
        except (anyio.ClosedResourceError, anyio.BrokenResourceError, OSError, ProcessLookupError):
            pass
        try:
            await read_stream.aclose()
        except (anyio.ClosedResourceError, anyio.BrokenResourceError):
            pass

    @staticmethod
    def _terminate(process: Any, force: bool) -> None:
        if process.returncode is not None:
            return
        if PLATFORM.startswith("win") and process.pid is not None:
            try:
                subprocess.run(
                    ["taskkill.exe", "/PID", str(process.pid), "/T", "/F"],
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                    check=False,
                    timeout=10,
                )
            except (OSError, subprocess.SubprocessError):
                pass
            return
        try:
            if force:
                process.kill()
            else:
                process.terminate()
        except (ProcessLookupError, OSError):
            pass


class MCPClient:
    """A managed MCP stdio connection to one flashbrowse server process."""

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
        validate_client_options(self.options)
        self._transport = StdioTransport(
            command,
            args,
            env=env,
            cwd=cwd,
            max_response_line_bytes=self.options.max_response_line_bytes,
            shutdown_timeout=self.options.shutdown_timeout,
        )
        self._session: Optional[Any] = None
        self._stack: Optional[_AsyncExitStack] = None
        self._write_stream: Optional[Any] = None
        self._initialize_result: Optional[Any] = None
        self._closing = False

    # -- context management ----------------------------------------------
    async def __aenter__(self) -> "MCPClient":
        """Start the client and return it for an `async with` block."""
        await self.start()
        return self

    async def __aexit__(self, *_: Any) -> None:
        """Close the client when an `async with` block ends."""
        await self.close()

    async def start(self) -> None:
        """Start the server process and complete the transport and session handshakes."""
        if self._session is not None:
            return
        stack = _AsyncExitStack()
        await stack.__aenter__()
        try:
            read_stream, write_stream = await stack.enter_async_context(self._transport.open())
            capped = BoundedWriteStream(write_stream, self.options.max_line_bytes, lambda: self._transport.stderr_tail)
            # Per-request timeouts are enforced by `_call` below, which reports
            # them as this package's own timeout error; the session's own
            # timeout would arrive as a second, differently shaped failure.
            session = ClientSession(
                read_stream,
                capped,
                read_timeout_seconds=None,
                client_info=types.Implementation(
                    name=self.options.client_name,
                    version=self.options.client_version or _client_version(),
                ),
            )
            await stack.enter_async_context(session)
        except BaseException:
            await stack.aclose()
            raise
        self._stack = stack
        self._session = session
        self._write_stream = capped

    @property
    def session(self) -> Any:
        """The underlying SDK session, raising when the client is not started."""
        if self._session is None:
            raise FlashbrowseMcpError("The MCP client is not started.")
        return self._session

    @property
    def negotiated_protocol_version(self) -> Optional[str]:
        """The protocol revision the server negotiated, or None before initialize."""
        return None if self._initialize_result is None else str(self._initialize_result.protocol_version)

    @property
    def server_info(self) -> Optional[Any]:
        """The server's implementation record, or None before initialize."""
        return None if self._initialize_result is None else self._initialize_result.server_info

    # -- protocol ---------------------------------------------------------
    async def initialize(self) -> Any:
        """Complete the initialize exchange under the initialize timeout."""
        try:
            with anyio.fail_after(self.options.initialize_timeout):
                result = await self.session.initialize()
        except TimeoutError:
            raise FlashbrowseMcpTimeoutError(
                f"MCP request 'initialize' timed out after {self.options.initialize_timeout} seconds.",
                method="initialize",
                stderr=self._transport.stderr_tail,
            ) from None
        except FlashbrowseMcpError:
            raise
        except BaseException as error:
            raise self._map_error(error, "initialize") from error
        if not getattr(result, "protocol_version", ""):
            raise FlashbrowseMcpError("The MCP server returned an invalid initialize result.", method="initialize")
        self._initialize_result = result
        return result

    async def list_tools(
        self, cursor: Optional[str] = None, *, timeout: Optional[float] = None, paginate: bool = True
    ) -> Any:
        """List the server's tools, following nextCursor unless asked not to."""

        async def operation() -> Any:
            collected: List[Any] = []
            next_cursor = cursor
            seen: Set[str] = set()
            while True:
                params = types.PaginatedRequestParams(cursor=next_cursor) if next_cursor else None
                page = await self.session.list_tools(params=params)
                if not paginate:
                    return page
                collected.extend(page.tools)
                next_cursor = getattr(page, "next_cursor", None)
                if not next_cursor or next_cursor in seen:
                    return types.ListToolsResult(tools=collected)
                seen.add(next_cursor)

        return await self._call("tools/list", operation, timeout)

    async def call_tool(
        self, name: str, arguments: Optional[Dict[str, Any]] = None, *, timeout: Optional[float] = None
    ) -> Any:
        """Call one tool and return the server's result unchanged."""
        if not name.strip():
            raise ValueError("Tool name must not be empty.")
        return await self._call("tools/call", lambda: self.session.call_tool(name, arguments or {}), timeout)

    async def notify(self, method: str, params: Optional[Dict[str, Any]] = None) -> None:
        """Send a JSON-RPC notification with an arbitrary method name."""
        if not method.strip():
            raise ValueError("MCP method must not be empty.")
        if self._write_stream is None:
            raise FlashbrowseMcpError("The MCP client is not started.", method=method)
        try:
            message = types.JSONRPCNotification(jsonrpc="2.0", method=method, params=params)
            await self._write_stream.send(SessionMessage(cast(Any, message)))
        except (anyio.ClosedResourceError, anyio.BrokenResourceError) as error:
            raise FlashbrowseMcpError(
                "The MCP server connection is closed.", method=method, stderr=self._transport.stderr_tail
            ) from error

    async def close(self) -> None:
        """Stop the server, bounded by the shutdown timeout."""
        if self._closing:
            return
        self._closing = True
        stack, self._stack = self._stack, None
        self._session = None
        self._write_stream = None
        if stack is not None:
            await stack.aclose()

    # -- helpers ----------------------------------------------------------
    async def _call(self, method: str, operation: Any, timeout: Optional[float]) -> Any:
        limit = self.options.request_timeout if timeout is None else timeout
        try:
            with anyio.fail_after(limit):
                return await operation()
        except TimeoutError:
            raise FlashbrowseMcpTimeoutError(
                f"MCP request '{method}' timed out after {limit} seconds.",
                method=method,
                stderr=self._transport.stderr_tail,
            ) from None
        except FlashbrowseMcpError:
            raise
        except BaseException as error:
            raise self._map_error(error, method) from error

    def _map_error(self, error: BaseException, method: str) -> FlashbrowseMcpError:
        stderr = self._transport.stderr_tail
        if self._transport.error is not None:
            stored = self._transport.error
            return FlashbrowseMcpError(str(stored), method=method, stderr=stderr, code=stored.code)
        remote = getattr(error, "error", None)
        code = getattr(remote, "code", None) if remote is not None else getattr(error, "code", None)
        data = getattr(remote, "data", None) if remote is not None else getattr(error, "data", None)
        message = (
            getattr(remote, "message", None)
            or getattr(error, "message", None)
            or str(error)
            or type(error).__name__
        )
        if isinstance(code, int) and not isinstance(code, bool):
            return FlashbrowseMcpError(str(message), code=code, method=method, data=data, stderr=stderr)
        if _connection_closed(error):
            return FlashbrowseMcpError(
                f"The MCP server connection closed during '{method}'.", method=method, stderr=stderr
            )
        return FlashbrowseMcpError(f"MCP request '{method}' failed: {message}", method=method, stderr=stderr)


class _AsyncExitStack:
    """An async exit stack, so this module does not depend on contextlib internals."""

    def __init__(self) -> None:
        self._callbacks: List[Any] = []

    async def __aenter__(self) -> "_AsyncExitStack":
        return self

    async def __aexit__(self, *_: Any) -> None:
        await self.aclose()

    async def enter_async_context(self, manager: Any) -> Any:
        value = await manager.__aenter__()
        self._callbacks.append(manager)
        return value

    async def aclose(self) -> None:
        while self._callbacks:
            manager = self._callbacks.pop()
            try:
                await manager.__aexit__(None, None, None)
            except BaseException:
                pass


def _connection_closed(error: BaseException) -> bool:
    names = {type(error).__name__, *(type(base).__name__ for base in type(error).__mro__)}
    if names & {
        "EndOfStream",
        "ClosedResourceError",
        "BrokenResourceError",
        "ConnectionClosedError",
        "ConnectionError",
    }:
        return True
    text = str(error).lower()
    return "connection closed" in text


def _client_version() -> str:
    from ._version import __version__

    return __version__


def validate_client_options(options: McpClientOptions) -> None:
    """Refuse option values that cannot work before a process is spawned."""
    for label, value in (
        ("request_timeout", options.request_timeout),
        ("initialize_timeout", options.initialize_timeout),
        ("shutdown_timeout", options.shutdown_timeout),
    ):
        if not isinstance(value, (int, float)) or isinstance(value, bool) or value <= 0:
            raise ValueError(f"{label} must be a positive number of seconds.")
    for label, value in (
        ("max_line_bytes", options.max_line_bytes),
        ("max_response_line_bytes", options.max_response_line_bytes),
    ):
        if not isinstance(value, int) or isinstance(value, bool) or value < 1:
            raise ValueError(f"{label} must be a positive integer.")
    if options.max_response_line_bytes < options.max_line_bytes:
        raise ValueError("max_response_line_bytes must not be smaller than max_line_bytes.")


__all__ = [
    "MCPClient",
    "StdioTransport",
    "BoundedWriteStream",
    "McpClientOptions",
    "FrameError",
    "require_mcp",
]
