"""Run the native binary and collect its output.

Output is bounded: stdout past `max_output_bytes` stops the process instead of
buffering the rest, and stderr keeps only its tail because it is reported, not
returned. A timeout that is set always ends the process, and so does an
oversized stream: both escalate from SIGTERM to SIGKILL, because a child that
ignores SIGTERM would otherwise run forever.
"""

from __future__ import annotations

import os
import platform
import signal
import subprocess
import threading
from typing import IO, List, Optional, Sequence

from ._args import global_args
from ._platform import PLATFORM
from ._resolver import BinaryResolver, environment
from .errors import (
    FlashbrowseError,
    FlashbrowseOutputLimitError,
    FlashbrowseTimeoutError,
)
from .options import FlashbrowseOptions, RunOptions, SpawnOptions

DEFAULT_MAX_OUTPUT_BYTES = 64 * 1024 * 1024
STDERR_EXCERPT_CHARS = 4000
TRUNCATED_PREFIX = "[stderr excerpt truncated]\n"
KILL_GRACE_SECONDS = 0.25
# `run` puts the child in its own session on POSIX, so a timed-out or oversized
# command can be stopped together with every browser it started.
OWN_SESSION = not PLATFORM.startswith("win")


def terminate_process(process: subprocess.Popen[bytes], force: bool = False, group: bool = False) -> None:
    """Stop a process, and its descendants on Windows and inside a POSIX group."""
    if process.poll() is not None:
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
        if process.poll() is None:
            try:
                process.kill()
            except OSError:
                pass
        return
    if group and process.pid is not None:
        try:
            os.killpg(process.pid, signal.SIGKILL if force else signal.SIGTERM)
            return
        except ProcessLookupError:
            return
        except OSError:
            pass
    try:
        if force:
            process.kill()
        else:
            process.terminate()
    except OSError:
        pass


class ProcessRunner:
    """Runs commands of one client with its global flags already applied."""

    def __init__(self, options: FlashbrowseOptions, resolver: BinaryResolver) -> None:
        self.options = options
        self.resolver = resolver

    def argv(self, args: Sequence[str]) -> List[str]:
        return [*global_args(self.options), *args]

    def spawn(self, args: Sequence[str], options: SpawnOptions) -> subprocess.Popen[bytes]:
        argv = self.argv(args)
        env = environment(self.options.env, options.env)
        executable = self.resolver.resolve()
        if options.inherit:
            stdin: Optional[IO[bytes]] = None
            stdout: Optional[IO[bytes]] = None
            stderr: Optional[IO[bytes]] = None
        else:
            stdin = subprocess.PIPE if options.stdin else subprocess.DEVNULL  # type: ignore[assignment]
            stdout = subprocess.PIPE if options.stdout else subprocess.DEVNULL  # type: ignore[assignment]
            stderr = subprocess.PIPE if options.stderr else subprocess.DEVNULL  # type: ignore[assignment]
        try:
            return subprocess.Popen(
                [executable, *argv],
                cwd=options.cwd or self.options.cwd,
                env=env,
                stdin=stdin,
                stdout=stdout,
                stderr=stderr,
                start_new_session=False,
            )
        except OSError as error:
            raise self.spawn_error(executable, argv, error) from error

    def run(self, args: Sequence[str], options: Optional[RunOptions] = None) -> str:
        settings = options or RunOptions()
        argv = self.argv(args)
        env = environment(self.options.env, settings.env)
        cwd = settings.cwd or self.options.cwd
        if settings.max_output_bytes < 1:
            raise ValueError("max_output_bytes must be positive.")
        executable = self.resolver.resolve()
        try:
            process = subprocess.Popen(
                [executable, *argv],
                cwd=cwd,
                env=env,
                stdin=subprocess.DEVNULL,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                start_new_session=OWN_SESSION,
            )
        except OSError as error:
            raise self.spawn_error(executable, argv, error) from error

        state = _Collector(settings.max_output_bytes, process, group=OWN_SESSION)
        threads = [
            threading.Thread(target=state.read_stdout, daemon=True),
            threading.Thread(target=state.read_stderr, daemon=True),
        ]
        for thread in threads:
            thread.start()
        try:
            process.wait(timeout=settings.timeout)
        except subprocess.TimeoutExpired:
            terminate_process(process, group=OWN_SESSION)
            try:
                process.wait(timeout=KILL_GRACE_SECONDS)
            except subprocess.TimeoutExpired:
                terminate_process(process, force=True, group=OWN_SESSION)
                process.wait()
            for thread in threads:
                thread.join(timeout=1.0)
            raise FlashbrowseTimeoutError(
                f"flashbrowse {' '.join(argv)} did not finish within {settings.timeout} seconds.",
                command=argv,
                binary_path=executable,
                stderr=state.stderr_excerpt(),
            ) from None
        for thread in threads:
            thread.join(timeout=5.0)
        output = state.stdout_text()
        excerpt = state.stderr_excerpt()
        if state.overflow_stream is not None:
            raise FlashbrowseOutputLimitError(
                f"flashbrowse {state.overflow_stream} exceeded the {settings.max_output_bytes} byte output limit.",
                command=argv,
                binary_path=executable,
                exit_code=process.returncode,
                stderr=excerpt,
            )
        if process.returncode == 0:
            return output
        if process.returncode is not None and process.returncode < 0:
            raised = -process.returncode
            reason = f"terminated by signal {raised}"
            raise FlashbrowseError(
                f"flashbrowse {reason}{':' + ' ' + excerpt.strip() if excerpt else ''}",
                command=argv,
                binary_path=executable,
                signal=raised,
                stderr=excerpt,
            )
        detail = f": {excerpt.strip()}" if excerpt.strip() else ""
        raise FlashbrowseError(
            f"flashbrowse exited with code {process.returncode}{detail}",
            command=argv,
            binary_path=executable,
            exit_code=process.returncode,
            stderr=excerpt,
        )

    def spawn_error(self, executable: str, argv: Sequence[str], error: OSError) -> FlashbrowseError:
        configured = self.options.binary_path
        if configured is None and self.options.env:
            configured = self.options.env.get("FLASHBROWSE_BIN")
        if isinstance(error, FileNotFoundError) and not configured:
            message = (
                f"Could not locate a flashbrowse executable for {PLATFORM}/{platform.machine()}. "
                "Install one, or set binary_path or FLASHBROWSE_BIN."
            )
        else:
            message = f"Could not start flashbrowse executable {executable}: {error}"
        return FlashbrowseError(message, command=argv, binary_path=executable, stderr=str(error))


class _Collector:
    """Reads a child's two pipes while bounding what is kept."""

    def __init__(self, limit: int, process: subprocess.Popen[bytes], group: bool = False) -> None:
        self.limit = limit
        self.process = process
        self.group = group
        self.stdout_chunks: List[bytes] = []
        self.stdout_bytes = 0
        self.stderr_chunks: List[bytes] = []
        self.stderr_bytes = 0
        self.overflow_stream: Optional[str] = None
        self._lock = threading.Lock()

    def read_stdout(self) -> None:
        stream = self.process.stdout
        if stream is None:
            return
        self._drain(stream, "stdout")

    def read_stderr(self) -> None:
        stream = self.process.stderr
        if stream is None:
            return
        self._drain(stream, "stderr")

    def _drain(self, stream: IO[bytes], name: str) -> None:
        while True:
            try:
                chunk = stream.read(65536)
            except (OSError, ValueError):
                return
            if not chunk:
                return
            if name != "stdout":
                with self._lock:
                    self.stderr_bytes += len(chunk)
                    self.stderr_chunks.append(chunk)
                    self._trim_stderr()
                continue
            with self._lock:
                if self.overflow_stream is not None:
                    return
                total = self.stdout_bytes + len(chunk)
                if total <= self.limit:
                    self.stdout_bytes = total
                    self.stdout_chunks.append(chunk)
                    continue
                self.overflow_stream = "stdout"
            self._stop_over_limit()
            return

    def _stop_over_limit(self) -> None:
        """End a child that wrote past the limit, escalating past a refused SIGTERM.

        This runs on the reader's own thread, and outside the lock: the caller
        may be waiting with no deadline at all, so nothing else would ever stop
        the child, and the stderr reader still has to be able to run.
        """
        terminate_process(self.process, group=self.group)
        try:
            self.process.wait(timeout=KILL_GRACE_SECONDS)
            return
        except subprocess.TimeoutExpired:
            pass
        terminate_process(self.process, force=True, group=self.group)

    def _trim_stderr(self) -> None:
        while sum(len(chunk) for chunk in self.stderr_chunks) > STDERR_EXCERPT_CHARS * 4:
            self.stderr_chunks.pop(0)

    def stdout_text(self) -> str:
        with self._lock:
            data = b"".join(self.stdout_chunks)
        return data.decode("utf-8", "replace")

    def stderr_excerpt(self) -> str:
        with self._lock:
            data = b"".join(self.stderr_chunks)
        text = data.decode("utf-8", "replace")
        truncated = self.stderr_bytes > len(data)
        if len(text) > STDERR_EXCERPT_CHARS:
            truncated = True
            text = text[-STDERR_EXCERPT_CHARS:]
        return f"{TRUNCATED_PREFIX}{text}" if truncated else text
