"""Helpers shared by the conformance cases and the unit tests."""

from __future__ import annotations

import hashlib
import io
import json
import sys
import tarfile
import threading
from contextlib import contextmanager
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Dict, Iterator, List, Mapping, Optional, Sequence

from flashbrowse import Flashbrowse, FlashbrowseOptions
from flashbrowse._pin import NativeAsset, NativePin, normalise_arch, normalise_os

FIXTURES = Path(__file__).parent / "fixtures"


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def tarball(executable_name: str = "flashbrowse", payload: Optional[bytes] = None) -> bytes:
    """A tar.gz shaped like a published archive, holding one executable."""
    body = payload if payload is not None else b"#!/bin/sh\necho fake\n"
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w:gz") as bundle:
        info = tarfile.TarInfo(executable_name)
        info.size = len(body)
        info.mode = 0o755
        bundle.addfile(info, io.BytesIO(body))
        readme = tarfile.TarInfo("README.md")
        readme_data = b"# flashbrowse\n"
        readme.size = len(readme_data)
        bundle.addfile(readme, io.BytesIO(readme_data))
    return buffer.getvalue()


def executable_in(archive: bytes, executable_name: str = "flashbrowse") -> bytes:
    """The named file inside a tar.gz archive."""
    with tarfile.open(fileobj=io.BytesIO(archive), mode="r:gz") as bundle:
        for member in bundle.getmembers():
            if member.isfile() and Path(member.name).name == executable_name:
                stream = bundle.extractfile(member)
                if stream is not None:
                    return stream.read()
    raise AssertionError(f"{executable_name} is not in the archive")


def make_pin(
    archive: bytes,
    name: str = "flashbrowse-fixture.tar.gz",
    *,
    min_glibc: Optional[str] = None,
    binary_sha256: Optional[str] = None,
) -> NativePin:
    """A pin describing one fake archive for this platform."""
    from flashbrowse import _resolver

    asset = NativeAsset(
        name=name,
        os_name=normalise_os(),
        arch=normalise_arch(),
        archive_format="tar.gz",
        executable="flashbrowse",
        size=len(archive),
        sha256=sha256(archive),
        binary_sha256=binary_sha256 if binary_sha256 is not None else sha256(executable_in(archive)),
        min_glibc=min_glibc,
    )
    _ = _resolver
    return NativePin(
        schema=1,
        repository="nhrbuilds/flashbrowse",
        tag="v0.0.1",
        version="0.0.1",
        commit=None,
        release_url="https://example.invalid/v0.0.1",
        assets=[asset],
    )


@contextmanager
def serve_directory(directory: Path) -> Iterator[str]:
    """Serve a directory over HTTP and yield its base URL."""
    handler = partial(SimpleHTTPRequestHandler, directory=str(directory))
    server = ThreadingHTTPServer(("127.0.0.1", 0), handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        host, port = server.server_address[0], server.server_address[1]
        yield f"http://{host}:{port}"
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)


def pin_for_archive(archive: bytes, *, binary_sha256: Optional[str] = None) -> NativePin:
    """A pin whose archive digests match `archive`, whether or not it holds a binary."""
    return make_pin(archive, binary_sha256=binary_sha256 or "0" * 64)


def fake_client(executable: Path, env: Mapping[str, str], **global_options: object) -> Flashbrowse:
    """A client pointed at a fake executable, with an isolated environment."""
    options = FlashbrowseOptions(binary_path=str(executable), env=dict(env), **global_options)  # type: ignore[arg-type]
    return Flashbrowse(options)


def mcp_client_command(script: Path) -> List[str]:
    return [sys.executable, str(script)]


def records(path: Path) -> List[Dict[str, object]]:
    if not path.exists():
        return []
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]


def last_argv(path: Path) -> List[str]:
    entries = records(path)
    assert entries, f"the fake binary recorded no invocation in {path}"
    return list(entries[-1]["argv"])  # type: ignore[arg-type]


def write_script(directory: Path, name: str = "flashbrowse") -> Path:
    """A fake flashbrowse executable in `directory`."""
    directory.mkdir(parents=True, exist_ok=True)
    script = directory / name
    source = (FIXTURES / "fake_flashbrowse.py").read_text(encoding="utf-8")
    script.write_text(f"#!{sys.executable}\n" + source.split("\n", 1)[1], encoding="utf-8")
    script.chmod(0o755)
    return script


def wait_for_file(path: Path, timeout: float = 5.0) -> bool:
    import time

    deadline = time.time() + timeout
    while time.time() < deadline:
        if path.exists():
            return True
        time.sleep(0.01)
    return False


def alive(pid: Optional[int]) -> bool:
    import errno
    import os

    if not pid:
        return False
    try:
        os.kill(pid, 0)
    except OSError as error:
        return error.errno == errno.EPERM
    return True


def unused(*values: Sequence[object]) -> None:
    _ = values
