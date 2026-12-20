"""The typed failures this package raises.

`FlashbrowseError` describes a failed launch or a non-zero flashbrowse exit and
carries the command that failed, the executable it ran, the exit code, the
signal that killed it, and the tail of its stderr. `FlashbrowseMcpError` adds
the JSON-RPC code, the method and the server's `data` payload.

The command is exposed as `command`, not `args`: `BaseException.args` already
exists and carries the exception's own arguments.
"""

from __future__ import annotations

from typing import Any, Optional, Sequence, Tuple


class FlashbrowseError(Exception):
    """A flashbrowse process failed, or could not be started."""

    def __init__(
        self,
        message: str,
        *,
        command: Sequence[str] = (),
        binary_path: str = "",
        exit_code: Optional[int] = None,
        signal: Optional[int] = None,
        stderr: str = "",
    ) -> None:
        super().__init__(message)
        self.command: Tuple[str, ...] = tuple(command)
        self.binary_path = binary_path
        self.exit_code = exit_code
        self.signal = signal
        self.stderr = stderr

    def __str__(self) -> str:
        return str(self.args[0]) if self.args else self.__class__.__name__


class FlashbrowseBinaryError(FlashbrowseError):
    """The native binary could not be found, downloaded, or verified."""


class FlashbrowseVerificationError(FlashbrowseBinaryError):
    """A download or a cached binary did not match its pinned digest."""


class FlashbrowseTimeoutError(FlashbrowseError):
    """A command was still running when its timeout elapsed."""


class FlashbrowseOutputLimitError(FlashbrowseError):
    """A command produced more output than the configured limit."""


class FlashbrowseSessionError(FlashbrowseError):
    """A persistent session could not be opened, closed, or read."""


class FlashbrowseDependencyError(FlashbrowseError):
    """An optional dependency this feature needs is missing or too old."""


class FlashbrowseMcpError(FlashbrowseError):
    """An MCP transport, framing, or JSON-RPC error."""

    def __init__(
        self,
        message: str,
        *,
        code: Optional[int] = None,
        method: Optional[str] = None,
        data: Any = None,
        stderr: str = "",
        command: Sequence[str] = (),
        binary_path: str = "",
        exit_code: Optional[int] = None,
        signal: Optional[int] = None,
    ) -> None:
        # The base fields are accepted here too, so one handler can read
        # `exit_code` and `signal` off any error in this hierarchy.
        super().__init__(
            message,
            command=command,
            binary_path=binary_path,
            exit_code=exit_code,
            signal=signal,
            stderr=stderr,
        )
        self.code = code
        self.method = method
        self.data = data


class FlashbrowseMcpTimeoutError(FlashbrowseMcpError, FlashbrowseTimeoutError):
    """An MCP request did not answer within its timeout."""
