"""The native release this client drives, read from the repository pin.

`pins/native.json` at the repository root is the single source of truth for
every language client; this module reads the copy written into the package by
`tools/sync_pins.py`, which downloads each archive and re-hashes it.
"""

from __future__ import annotations

import json
import platform
import sys
from dataclasses import dataclass
from importlib import resources
from typing import Dict, List, Optional

PIN_RESOURCE = "native.json"


@dataclass(frozen=True)
class NativeAsset:
    """One platform archive the release publishes."""

    name: str
    os_name: str
    arch: str
    archive_format: str
    executable: str
    size: int
    sha256: str
    binary_sha256: str
    min_glibc: Optional[str]

    @property
    def download_name(self) -> str:
        """The published asset name, which is also the file name it downloads to."""
        return self.name


@dataclass(frozen=True)
class NativePin:
    """The pinned native release."""

    schema: int
    repository: str
    tag: str
    version: str
    commit: Optional[str]
    release_url: str
    assets: List[NativeAsset]

    def asset_for(self, os_name: str, arch: str) -> Optional[NativeAsset]:
        """The asset this release publishes for a platform, or None when it publishes none."""
        for asset in self.assets:
            if asset.os_name == os_name and asset.arch == arch:
                return asset
        return None

    def archive_url(self, asset: NativeAsset, base_url: Optional[str] = None) -> str:
        """Where an asset downloads from: a mirror when one is set, the release otherwise."""
        if base_url is not None:
            return f"{base_url.rstrip('/')}/{asset.name}"
        return f"https://github.com/{self.repository}/releases/download/{self.tag}/{asset.name}"


def normalise_os(value: Optional[str] = None) -> str:
    """Map a platform name onto the pin's vocabulary."""
    raw = (value or sys.platform).lower()
    if raw.startswith("linux"):
        return "linux"
    if raw.startswith(("darwin", "macos", "mac")):
        return "macos"
    if raw.startswith(("win", "cygwin", "msys")):
        return "windows"
    return raw


def normalise_arch(value: Optional[str] = None) -> str:
    """Map a machine name onto the pin's vocabulary."""
    raw = (value or platform.machine()).lower()
    aliases: Dict[str, str] = {
        "x86_64": "x86_64",
        "amd64": "x86_64",
        "x64": "x86_64",
        "aarch64": "aarch64",
        "arm64": "aarch64",
    }
    return aliases.get(raw, raw)


def load_pin() -> NativePin:
    """Read the pin bundled with this package."""
    text = resources.files("flashbrowse._pins").joinpath(PIN_RESOURCE).read_text(encoding="utf-8")
    return pin_from_dict(json.loads(text))


def pin_from_dict(payload: object) -> NativePin:
    if not isinstance(payload, dict):
        raise ValueError("The native pin must be a JSON object.")
    assets = payload.get("assets")
    if not isinstance(assets, list) or not assets:
        raise ValueError("The native pin lists no assets.")
    parsed: List[NativeAsset] = []
    for entry in assets:
        if not isinstance(entry, dict):
            raise ValueError("The native pin holds an asset that is not an object.")
        parsed.append(
            NativeAsset(
                name=str(entry["name"]),
                os_name=str(entry["os"]),
                arch=str(entry["arch"]),
                archive_format=str(entry.get("format", "tar.gz")),
                executable=str(entry["executable"]),
                size=int(entry["size"]),
                sha256=str(entry["sha256"]),
                binary_sha256=str(entry["binary_sha256"]),
                min_glibc=entry.get("min_glibc") if isinstance(entry.get("min_glibc"), str) else None,
            )
        )
    return NativePin(
        schema=int(payload.get("schema", 1)),
        repository=str(payload.get("repository", "")),
        tag=str(payload.get("tag", "")),
        version=str(payload.get("version", "")),
        commit=payload.get("commit") if isinstance(payload.get("commit"), str) else None,
        release_url=str(payload.get("release_url", "")),
        assets=parsed,
    )
