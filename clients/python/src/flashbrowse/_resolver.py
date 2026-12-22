"""Find, verify, and if necessary download the native flashbrowse binary.

Resolution order, mirroring the npm wrapper with a download in place of the
per-platform npm packages:

1. `binary_path` or `FLASHBROWSE_BIN`, when set;
2. a managed copy in the cache directory, re-verified against the pin;
3. `flashbrowse` on `PATH`, skipping an npm JavaScript shim;
4. the pinned archive for this platform, downloaded, verified, extracted, and
   verified again.

Every reuse is verified: the cached binary is hashed against the pin's
`binary_sha256` before it runs, and an archive is only extracted when its
length and SHA-256 are the published ones.
"""

from __future__ import annotations

import hashlib
import io
import os
import shutil
import tarfile
import tempfile
import time
import urllib.error
import urllib.request
import zipfile
from pathlib import Path
from typing import Dict, List, Mapping, Optional, Tuple

from . import _pin
from ._platform import PLATFORM
from .errors import FlashbrowseBinaryError, FlashbrowseVerificationError
from .options import FlashbrowseOptions

CHUNK_BYTES = 256 * 1024
MAX_ARCHIVE_BYTES = 64 * 1024 * 1024
USER_AGENT = "flashbrowse-py"
SHIM_PREFIXES = (b"#!/usr/bin/env node", b"#!/usr/bin/node", b"@echo off", b"@ECHO off")


def environment(configured: Optional[Mapping[str, str]], override: Optional[Mapping[str, str]]) -> Dict[str, str]:
    """The child's environment: this process, then the client, then the call."""
    merged: Dict[str, str] = dict(os.environ)
    if configured:
        merged.update({str(key): str(value) for key, value in configured.items()})
    if override:
        merged.update({str(key): str(value) for key, value in override.items()})
    return merged


def cache_root(options: FlashbrowseOptions, env: Mapping[str, str]) -> Path:
    explicit = options.cache_dir or env.get("FLASHBROWSE_PY_CACHE")
    if explicit:
        return Path(explicit).expanduser()
    if _pin.normalise_os() == "windows":
        base = env.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        return Path(base) / "flashbrowse-py"
    base = env.get("XDG_CACHE_HOME") or str(Path(env.get("HOME") or str(Path.home())) / ".cache")
    return Path(base) / "flashbrowse-py"


def runtime_glibc() -> Optional[Tuple[int, int]]:
    """The glibc the interpreter runs against, or None when there is none."""
    if not PLATFORM.startswith("linux"):
        return None
    try:
        reported = os.confstr("CS_GNU_LIBC_VERSION")
    except (AttributeError, OSError, ValueError):
        return None
    if not reported:
        return None
    parts = reported.split()
    if len(parts) < 2:
        return None
    try:
        major, minor = parts[1].split(".", 1)
        return int(major), int(minor)
    except ValueError:
        return None


def parse_version(value: str) -> Tuple[int, int]:
    major, _, rest = value.partition(".")
    minor = rest.split(".", 1)[0]
    return int(major), int(minor)


class BinaryResolver:
    """Resolves the executable every command of one client runs."""

    def __init__(self, options: FlashbrowseOptions, env: Optional[Mapping[str, str]] = None) -> None:
        self.options = options
        self.env = environment(options.env, env)
        self.pin = _pin.load_pin()

    # -- public surface ---------------------------------------------------
    def configured_path(self) -> Optional[str]:
        return self.options.binary_path or self.env.get("FLASHBROWSE_BIN")

    def resolve(self) -> str:
        """Return the binary to run, downloading the pin when nothing is installed."""
        configured = self.configured_path()
        if configured:
            if os.sep in configured or (os.altsep is not None and os.altsep in configured) or os.path.isabs(configured):
                base = self.options.cwd or os.getcwd()
                return str(Path(base, configured).resolve())
            return configured

        cached = self.cached_binary()
        if cached is not None:
            return str(cached)

        found = self.find_on_path()
        if found is not None:
            return found

        return str(self.install())

    def cached_binary(self) -> Optional[Path]:
        """The verified managed copy, or None when it is missing or does not match."""
        target = self.target()
        if target is None:
            return None
        asset = self.pin.asset_for(target[0], target[1])
        if asset is None:
            return None
        candidate = self.install_root(asset) / asset.executable
        if not candidate.is_file():
            return None
        try:
            self.verify(candidate, asset)
        except FlashbrowseVerificationError:
            # A cached file that does not match the pin is not run: it is
            # removed and the pinned archive installed in its place.
            self.discard(str(candidate))
            return None
        self.make_executable(candidate)
        return candidate

    def find_on_path(self) -> Optional[str]:
        windows = _pin.normalise_os() == "windows"
        names: List[str] = (
            ["flashbrowse.exe", "flashbrowse.bat", "flashbrowse"] if windows else ["flashbrowse"]
        )
        base = self.options.cwd or os.getcwd()
        saw_shim = False
        for directory in self.env.get("PATH", "").split(os.pathsep):
            if not directory:
                continue
            for name in names:
                candidate = Path(base, directory, name)
                try:
                    if not candidate.is_file():
                        continue
                except OSError:
                    continue
                if _pin.normalise_os() != "windows" and not os.access(str(candidate), os.X_OK):
                    continue
                if self.is_javascript_shim(candidate):
                    saw_shim = True
                    continue
                return str(candidate.resolve())
        if saw_shim:
            raise FlashbrowseBinaryError(
                "The flashbrowse command on PATH is an npm JavaScript shim. Install the platform package, "
                "or set binary_path or FLASHBROWSE_BIN to the native executable.",
                binary_path="flashbrowse",
            )
        return None

    def install(self) -> Path:
        """Download, verify, extract, and install the pinned archive for this platform."""
        target = self.target()
        if target is None:
            raise FlashbrowseBinaryError(self.no_archive_message(), binary_path="flashbrowse")
        asset = self.pin.asset_for(*target)
        if asset is None:
            raise FlashbrowseBinaryError(
                f"The pinned native release {self.pin.tag} publishes no archive for {target[0]}/{target[1]}.",
                binary_path="flashbrowse",
            )
        self.check_glibc(asset)
        archive_bytes = self.download(asset)
        executable_bytes = self.extract(asset, archive_bytes)
        digest = hashlib.sha256(executable_bytes).hexdigest()
        if digest != asset.binary_sha256:
            raise FlashbrowseVerificationError(
                f"The executable inside {asset.name} hashes to {digest}, the pin says {asset.binary_sha256}.",
                binary_path=asset.executable,
            )
        return self.install_bytes(asset, executable_bytes)

    def install_bytes(self, asset: _pin.NativeAsset, contents: bytes) -> Path:
        directory = self.install_root(asset)
        self.make_cache_directory(directory, asset)
        destination = directory / asset.executable
        try:
            handle, temporary = tempfile.mkstemp(prefix=".flashbrowse-", dir=str(directory))
        except OSError as error:
            raise self.cache_error(directory, error, asset) from error
        try:
            with os.fdopen(handle, "wb") as stream:
                stream.write(contents)
                stream.flush()
                os.fsync(stream.fileno())
            os.chmod(temporary, 0o755)
            os.replace(temporary, destination)
        except OSError as error:
            self.discard(temporary)
            raise self.cache_error(directory, error, asset) from error
        except BaseException:
            self.discard(temporary)
            raise
        return destination

    def make_cache_directory(self, directory: Path, asset: _pin.NativeAsset) -> None:
        try:
            directory.mkdir(parents=True, exist_ok=True)
        except OSError as error:
            raise self.cache_error(directory, error, asset) from error

    @staticmethod
    def cache_error(directory: Path, error: OSError, asset: _pin.NativeAsset) -> FlashbrowseBinaryError:
        """A cache the client cannot write is a binary problem, not a bare OSError."""
        return FlashbrowseBinaryError(
            f"Could not write the flashbrowse cache at {directory}: {error}. "
            "Point cache_dir or FLASHBROWSE_PY_CACHE at a writable directory.",
            binary_path=asset.executable,
        )

    @staticmethod
    def discard(path: str) -> None:
        try:
            os.unlink(path)
        except OSError:
            pass

    def install_root(self, asset: _pin.NativeAsset) -> Path:
        return cache_root(self.options, self.env) / self.pin.tag / f"{asset.os_name}-{asset.arch}"

    def no_archive_message(self) -> str:
        """Why this host has no pinned archive, naming the real reason."""
        os_name = _pin.normalise_os()
        if os_name == "linux" and runtime_glibc() is None:
            return (
                f"The pinned native release {self.pin.tag} publishes a Linux archive, but it links against glibc "
                "and this host reports none (a musl host, or one without a glibc version to report). "
                "Set binary_path or FLASHBROWSE_BIN to a build for this host."
            )
        return (
            f"The pinned native release {self.pin.tag} publishes no archive for "
            f"{os_name}/{_pin.normalise_arch()}. Set binary_path or FLASHBROWSE_BIN to a flashbrowse executable."
        )

    def target(self) -> Optional[Tuple[str, str]]:
        os_name = _pin.normalise_os()
        arch = _pin.normalise_arch()
        if os_name == "linux" and runtime_glibc() is None:
            # A musl host has no glibc to compare, and the published Linux
            # archives link against it.
            return None
        return os_name, arch

    def verify(self, path: Path, asset: _pin.NativeAsset) -> None:
        if not path.is_file():
            raise FlashbrowseVerificationError(f"{path} is missing.", binary_path=str(path))
        digest = self.file_sha256(path)
        if digest != asset.binary_sha256:
            raise FlashbrowseVerificationError(
                f"{path} hashes to {digest}, the pin says {asset.binary_sha256}.", binary_path=str(path)
            )

    # -- helpers ----------------------------------------------------------
    def check_glibc(self, asset: _pin.NativeAsset) -> None:
        if asset.min_glibc is None:
            return
        actual = runtime_glibc()
        required = parse_version(asset.min_glibc)
        if actual is None:
            raise FlashbrowseBinaryError(
                f"The {asset.name} archive links against glibc {asset.min_glibc}, and this host has no glibc. "
                "Set binary_path or FLASHBROWSE_BIN to a compatible executable.",
                binary_path=asset.executable,
            )
        if actual < required:
            raise FlashbrowseBinaryError(
                f"The bundled flashbrowse binary requires glibc {asset.min_glibc} or newer; this host has "
                f"{actual[0]}.{actual[1]}. Set binary_path or FLASHBROWSE_BIN to a compatible executable.",
                binary_path=asset.executable,
                stderr=f"The bundled Linux binary requires glibc {asset.min_glibc} or newer.",
            )

    def download(self, asset: _pin.NativeAsset) -> bytes:
        base_url = self.options.download_base_url or self.env.get("FLASHBROWSE_DOWNLOAD_BASE_URL")
        url = self.pin.archive_url(asset, base_url)
        request = urllib.request.Request(
            url, headers={"user-agent": USER_AGENT, "accept": "application/octet-stream"}
        )
        digest = hashlib.sha256()
        chunks: List[bytes] = []
        received = 0
        # `download_timeout` bounds one read; a server that drips bytes forever
        # keeps every read inside it, so the download also has an overall
        # deadline, checked each time bytes arrive.
        deadline = time.monotonic() + self.options.download_timeout
        ceiling = min(asset.size, MAX_ARCHIVE_BYTES)
        try:
            with urllib.request.urlopen(request, timeout=self.options.download_timeout) as response:
                while True:
                    chunk = response.read1(CHUNK_BYTES)
                    if not chunk:
                        break
                    received += len(chunk)
                    if received > ceiling:
                        raise FlashbrowseVerificationError(
                            f"{asset.name} sent more than the {ceiling} bytes it may carry.",
                            binary_path=asset.executable,
                        )
                    if time.monotonic() > deadline:
                        raise FlashbrowseBinaryError(
                            f"Could not download {asset.name}: it did not finish within "
                            f"{self.options.download_timeout} seconds.",
                            binary_path=asset.executable,
                        )
                    digest.update(chunk)
                    chunks.append(chunk)
        except urllib.error.HTTPError as error:
            raise FlashbrowseBinaryError(
                f"Could not download {asset.name}: HTTP {error.code} from {url}.", binary_path=asset.executable
            ) from error
        except urllib.error.URLError as error:
            raise FlashbrowseBinaryError(
                f"Could not download {asset.name}: {error.reason}.", binary_path=asset.executable
            ) from error
        except TimeoutError as error:
            raise FlashbrowseBinaryError(
                f"Could not download {asset.name}: the connection timed out after "
                f"{self.options.download_timeout} seconds of silence.",
                binary_path=asset.executable,
            ) from error
        if received != asset.size:
            raise FlashbrowseVerificationError(
                f"{asset.name} arrived with {received} bytes, the pin says {asset.size}.", binary_path=asset.executable
            )
        actual = digest.hexdigest()
        if actual != asset.sha256:
            raise FlashbrowseVerificationError(
                f"{asset.name} hashes to {actual}, the pin says {asset.sha256}.", binary_path=asset.executable
            )
        return b"".join(chunks)

    def extract(self, asset: _pin.NativeAsset, archive: bytes) -> bytes:
        stream = io.BytesIO(archive)
        try:
            if asset.archive_format == "zip":
                with zipfile.ZipFile(stream) as bundle:
                    for name in bundle.namelist():
                        if Path(name).name == asset.executable:
                            return bundle.read(name)
            else:
                with tarfile.open(fileobj=stream, mode="r:gz") as bundle:
                    for member in bundle.getmembers():
                        if member.isfile() and Path(member.name).name == asset.executable:
                            extracted = bundle.extractfile(member)
                            if extracted is None:
                                break
                            return extracted.read()
        except (tarfile.TarError, zipfile.BadZipFile, EOFError, OSError) as error:
            # A damaged archive is a verification failure, not a leak of the
            # archive library's own error type.
            raise FlashbrowseVerificationError(
                f"{asset.name} could not be read as a {asset.archive_format} archive: {error}",
                binary_path=asset.executable,
            ) from error
        raise FlashbrowseVerificationError(
            f"{asset.name} carries no file named {asset.executable}.", binary_path=asset.executable
        )

    def is_javascript_shim(self, path: Path) -> bool:
        try:
            with path.open("rb") as stream:
                prefix = stream.read(256)
        except OSError:
            return False
        return any(prefix.startswith(candidate) for candidate in SHIM_PREFIXES)

    def make_executable(self, path: Path) -> None:
        if _pin.normalise_os() == "windows":
            return
        try:
            mode = path.stat().st_mode
            if mode & 0o111 != 0o111:
                os.chmod(path, mode | 0o755)
        except OSError:
            pass

    @staticmethod
    def file_sha256(path: Path) -> str:
        digest = hashlib.sha256()
        with path.open("rb") as stream:
            while True:
                chunk = stream.read(CHUNK_BYTES)
                if not chunk:
                    break
                digest.update(chunk)
        return digest.hexdigest()


def executable_on_path(name: str, env: Mapping[str, str]) -> Optional[str]:
    """A plain `PATH` lookup, used by the console script's self-check."""
    return shutil.which(name, path=env.get("PATH"))


__all__ = [
    "BinaryResolver",
    "cache_root",
    "environment",
    "executable_on_path",
    "parse_version",
    "runtime_glibc",
]

