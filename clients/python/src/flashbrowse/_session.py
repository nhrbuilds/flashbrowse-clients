"""Persistent session state, mirroring the native CLI's records.

A `--session-id` leaves a JSON record under `<cache>/flashbrowse/sessions`, and
this module reads it to answer two questions the wrapper must get right: whether
an id is already taken by a live browser, and whether a record's browser still
exists. It also serialises concurrent opens of one id with a lock file whose
mtime is restamped while the holder is alive.
"""

from __future__ import annotations

import errno
import json
import os
import subprocess
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path
from typing import Any, Dict, Mapping, Optional

from ._platform import PLATFORM
from .errors import FlashbrowseSessionError

SUPPORTED_SESSION_SCHEMA = 4
SESSION_ID_PATTERN = r"^[A-Za-z0-9_-]{1,64}$"
LOCK_STALE_SECONDS = 30.0
LOCK_HEARTBEAT_SECONDS = 5.0
ATTACHED_CLOSE_TIMEOUT = 5.0

# One reservation table per process, shared by every Flashbrowse instance, so
# two clients in one program cannot open the same id at the same time.
_active: Dict[str, str] = {}
_active_lock = threading.Lock()


def reserve(session_path: str, state: str) -> None:
    with _active_lock:
        _active[session_path] = state


def release_reservation(session_path: str) -> None:
    with _active_lock:
        _active.pop(session_path, None)


def reservation(session_path: str) -> Optional[str]:
    with _active_lock:
        return _active.get(session_path)


def sessions_root(env: Mapping[str, str]) -> Path:
    if PLATFORM.startswith("win"):
        base = env.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        return Path(base) / "flashbrowse"
    base = env.get("XDG_CACHE_HOME") or str(Path(env.get("HOME") or str(Path.home())) / ".cache")
    return Path(base) / "flashbrowse"


def persistent_session_path(session_id: str, env: Mapping[str, str]) -> Optional[str]:
    """The record path for an id, or None when the id is not one the CLI accepts.

    The CLI keeps records under the cache root, never under the working
    directory, so the path does not depend on where a command runs.
    """
    if not _valid_id(session_id):
        return None
    return str((sessions_root(env) / "sessions" / f"{session_id}.json").resolve())


def _valid_id(session_id: str) -> bool:
    if not session_id or len(session_id) > 64:
        return False
    return all(character.isascii() and (character.isalnum() or character in "_-") for character in session_id)


def read_session_record(path: str) -> Optional[Dict[str, Any]]:
    try:
        contents = Path(path).read_text(encoding="utf-8")
    except FileNotFoundError:
        return None
    except OSError as error:
        raise FlashbrowseSessionError(f"Could not read the persistent session file {path}: {error}") from error
    try:
        record = json.loads(contents)
    except ValueError as error:
        raise FlashbrowseSessionError(
            f"Could not read the persistent session file {path}. Remove it to continue."
        ) from error
    if not isinstance(record, dict):
        raise FlashbrowseSessionError(f"Could not read the persistent session file {path}. Remove it to continue.")
    return record


def session_file_exists(path: str) -> bool:
    return Path(path).exists()


def process_is_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    try:
        os.kill(pid, 0)
    except OSError as error:
        return error.errno == errno.EPERM
    return True


def read_process_start_time(pid: int) -> Optional[str]:
    if not PLATFORM.startswith("linux"):
        return None
    try:
        contents = Path(f"/proc/{pid}/stat").read_text(encoding="utf-8")
    except OSError:
        return None
    tail = contents[contents.rfind(")") + 1 :].split()
    if len(tail) < 20:
        return None
    field = tail[19]
    return field if field.isdigit() else None


def pid_belongs_to_browser(pid: int, engine: str) -> bool:
    if PLATFORM.startswith("linux"):
        try:
            command = Path(f"/proc/{pid}/cmdline").read_bytes().replace(b"\x00", b" ").decode("utf-8", "replace")
        except OSError:
            return False
        return _matches_engine(command, engine)
    if PLATFORM == "darwin":
        try:
            completed = subprocess.run(
                ["ps", "-p", str(pid), "-o", "comm="],
                stdin=subprocess.DEVNULL,
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                check=False,
                timeout=10,
            )
        except (OSError, subprocess.SubprocessError):
            return False
        return completed.returncode == 0 and _matches_engine(completed.stdout.decode("utf-8", "replace"), engine)
    # Windows has no portable process-name probe; a live pid is the best
    # evidence available, and the native CLI answers the same way there.
    return True


def _matches_engine(command: str, engine: str) -> bool:
    lowered = command.lower()
    if engine == "firefox":
        return "firefox" in lowered
    return "chrome" in lowered or "chromium" in lowered


def session_record_is_live(record: Mapping[str, Any]) -> bool:
    pid = record.get("pid")
    if not isinstance(pid, int) or isinstance(pid, bool) or pid <= 0:
        return False
    if not process_is_alive(pid):
        return False
    engine = "firefox" if record.get("engine") == "firefox" else "chrome"
    return pid_belongs_to_browser(pid, engine)


class SessionLock:
    """An exclusive `open` lock for one session id."""

    def __init__(self, path: str, token: str, heartbeat: threading.Thread, stop: threading.Event) -> None:
        self.path = path
        self.token = token
        self._heartbeat = heartbeat
        self._stop = stop

    def release(self) -> None:
        self._stop.set()
        self._heartbeat.join(timeout=LOCK_HEARTBEAT_SECONDS + 1.0)
        record = _read_lock(self.path)
        if record is not None and record.get("token") == self.token:
            try:
                os.unlink(self.path)
            except OSError:
                pass


def acquire_session_lock(session_path: str) -> SessionLock:
    lock_path = f"{session_path}.open.lock"
    Path(lock_path).parent.mkdir(parents=True, exist_ok=True, mode=0o700)
    start_time = read_process_start_time(os.getpid())
    while True:
        token = uuid.uuid4().hex
        try:
            descriptor = os.open(lock_path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
        except FileExistsError:
            pass
        else:
            with os.fdopen(descriptor, "w", encoding="utf-8") as stream:
                json.dump({"pid": os.getpid(), "token": token, "startTime": start_time}, stream)
            stop = threading.Event()
            heartbeat = threading.Thread(
                target=_restamp, args=(lock_path, token, stop), name="flashbrowse-lock", daemon=True
            )
            heartbeat.start()
            return SessionLock(lock_path, token, heartbeat, stop)

        existing = _read_lock(lock_path)
        if existing is not None and _lock_is_held(lock_path, existing):
            raise FlashbrowseSessionError("A persistent session with this ID is opening in another process.")
        if existing is None and _lock_is_fresh(lock_path):
            raise FlashbrowseSessionError("A persistent session with this ID is opening in another process.")
        stale = f"{lock_path}.stale-{uuid.uuid4().hex}"
        try:
            os.replace(lock_path, stale)
        except FileNotFoundError:
            continue
        try:
            os.unlink(stale)
        except OSError:
            pass


def _restamp(lock_path: str, token: str, stop: threading.Event) -> None:
    while not stop.wait(LOCK_HEARTBEAT_SECONDS):
        record = _read_lock(lock_path)
        if record is None or record.get("token") != token:
            return
        now = time.time()
        try:
            os.utime(lock_path, (now, now))
        except OSError:
            return


def _read_lock(lock_path: str) -> Optional[Dict[str, Any]]:
    try:
        contents = Path(lock_path).read_text(encoding="utf-8")
    except FileNotFoundError:
        return None
    except OSError:
        return None
    try:
        record = json.loads(contents)
    except ValueError:
        # A new lock file is visible before its owner finishes writing JSON.
        return None
    if not isinstance(record, dict) or not isinstance(record.get("pid"), int):
        return None
    return record


def _lock_is_fresh(lock_path: str) -> bool:
    try:
        age = time.time() - os.stat(lock_path).st_mtime
    except OSError:
        return False
    return age < LOCK_STALE_SECONDS


def _lock_is_held(lock_path: str, record: Mapping[str, Any]) -> bool:
    pid = record.get("pid")
    if not isinstance(pid, int):
        return False
    if not process_is_alive(pid):
        return False
    recorded = record.get("startTime")
    actual = read_process_start_time(pid)
    if isinstance(recorded, str) and actual is not None:
        return recorded == actual
    return _lock_is_fresh(lock_path)


def close_attached_target(session_path: str, timeout: float = ATTACHED_CLOSE_TIMEOUT) -> None:
    """Close the tab of an attached session over Chrome's DevTools HTTP endpoint.

    The native `close` removes the record of an attached session but cannot end
    the tab it points at, so the wrapper does it while the endpoint still
    answers. Python has no stdlib WebSocket client, so this uses Chrome's
    `/json/close/<target>` endpoint, which is served on the same loopback port.
    """
    try:
        record = read_session_record(session_path)
    except FlashbrowseSessionError:
        return
    if record is None:
        return
    schema = record.get("schema")
    if isinstance(schema, (int, float)) and not isinstance(schema, bool) and schema > SUPPORTED_SESSION_SCHEMA:
        return
    if record.get("pid") != 0:
        return
    if (record.get("engine") or "chrome") == "firefox":
        return
    ws_url = record.get("browser_ws_url")
    target_id = record.get("target_id")
    if not isinstance(ws_url, str) or not isinstance(target_id, str) or not ws_url or not target_id:
        raise FlashbrowseSessionError(
            "The persistent session is attached to a browser, but its target details are missing."
        )
    base = _devtools_http_base(ws_url)
    if base is None:
        return
    request = urllib.request.Request(f"{base}/json/close/{urllib.parse.quote(target_id, safe='')}", method="GET")
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            response.read(4096)
    except urllib.error.HTTPError as error:
        body = error.read(4096).decode("utf-8", "replace")
        if error.code == 404 or "no target with given id" in body.lower():
            return
        raise FlashbrowseSessionError(f"Could not close attached browser tab: HTTP {error.code}") from error
    except (urllib.error.URLError, OSError) as error:
        raise FlashbrowseSessionError(f"Could not connect to the attached browser to close its tab: {error}") from error


def _devtools_http_base(ws_url: str) -> Optional[str]:
    """The loopback HTTP endpoint that serves the same browser, if there is one."""
    parsed = urllib.parse.urlparse(ws_url)
    if parsed.scheme != "ws":
        return None
    host = parsed.hostname or ""
    if host not in ("127.0.0.1", "localhost", "::1"):
        return None
    port = parsed.port or 80
    return f"http://{host}:{port}"
