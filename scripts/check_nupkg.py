#!/usr/bin/env python3
"""Check the shape of the .NET packages `dotnet pack` produces.

A package that builds is not a package that is ready to publish. This script
opens each `.nupkg` and fails when one of the things a consumer relies on is
missing: the README that NuGet shows, the XML documentation that an editor
reads beside a library assembly, a license expression, a repository URL, a
description, tags, and the symbols package that goes with a release.

Usage:
    python3 scripts/check_nupkg.py clients/dotnet/nupkgs
"""

from __future__ import annotations

import sys
import xml.etree.ElementTree as ElementTree
import zipfile
from pathlib import Path
from typing import List, Optional

REQUIRED_METADATA = (
    "id",
    "version",
    "authors",
    "description",
    "license",
    "repository",
    "tags",
)


class Problems:
    def __init__(self) -> None:
        self.items: List[str] = []

    def require(self, condition: bool, message: str) -> None:
        if not condition:
            self.items.append(message)


def local(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def metadata_of(archive: zipfile.ZipFile) -> Optional[ElementTree.Element]:
    for name in archive.namelist():
        if name.endswith(".nuspec") and "/" not in name:
            root = ElementTree.fromstring(archive.read(name))
            for element in root:
                if local(element.tag) == "metadata":
                    return element
    return None


def child(metadata: ElementTree.Element, name: str) -> Optional[ElementTree.Element]:
    for element in metadata:
        if local(element.tag) == name:
            return element
    return None


def check_package(path: Path, problems: Problems) -> None:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        metadata = metadata_of(archive)
        if metadata is None:
            problems.items.append(f"{path.name}: no metadata element")
            return

        for field in REQUIRED_METADATA:
            element = child(metadata, field)
            problems.require(
                element is not None and bool(element.text or element.attrib),
                f"{path.name}: metadata has no {field}",
            )

        description = child(metadata, "description")
        problems.require(
            description is not None and len((description.text or "").strip()) >= 40,
            f"{path.name}: the description is missing or too short to publish",
        )

        license_element = child(metadata, "license")
        problems.require(
            license_element is not None and (license_element.text or "").strip() == "Apache-2.0",
            f"{path.name}: the license is not the Apache-2.0 expression",
        )

        repository = child(metadata, "repository")
        problems.require(
            repository is not None
            and repository.attrib.get("url", "").startswith("https://github.com/nhrbuilds/flashbrowse-clients"),
            f"{path.name}: the repository URL does not name this repository",
        )

        problems.require(
            any(name == "README.md" or name.endswith("/README.md") for name in names),
            f"{path.name}: no README.md at the package root",
        )

        # The expression names the license; a consumer offline still needs its
        # text, and NuGet only carries the file a project packs.
        problems.require(
            any(name == "LICENSE" or name.lower().startswith("license") for name in names),
            f"{path.name}: no LICENSE text in the package",
        )

        libraries = [name for name in names if name.startswith("lib/") and name.endswith(".dll")]
        if libraries:
            documentation = [name for name in names if name.startswith("lib/") and name.endswith(".xml")]
            problems.require(
                bool(documentation),
                f"{path.name}: no XML documentation beside the library assembly",
            )
            for name in documentation:
                problems.require(
                    b"<member " in archive.read(name),
                    f"{path.name}: {name} documents no member",
                )

        if path.name.endswith(".nupkg"):
            symbols = path.with_name(path.name[: -len(".nupkg")] + ".snupkg")
            problems.require(symbols.exists(), f"{path.name}: no symbols package beside it")


def main(argv: Optional[List[str]] = None) -> int:
    arguments = sys.argv[1:] if argv is None else argv
    if len(arguments) != 1:
        print("usage: check_nupkg.py <directory with .nupkg files>", file=sys.stderr)
        return 2
    directory = Path(arguments[0])
    if not directory.is_dir():
        print(f"check_nupkg: {directory} is not a directory", file=sys.stderr)
        return 2
    packages = sorted(directory.glob("*.nupkg"))
    if not packages:
        print(f"check_nupkg: no package in {directory}", file=sys.stderr)
        return 1
    problems = Problems()
    for package in packages:
        check_package(package, problems)
    if problems.items:
        for problem in problems.items:
            print(problem, file=sys.stderr)
        return 1
    print(f"nupkg: {len(packages)} packages carry metadata, README, LICENSE, XML docs, and symbols")
    return 0


if __name__ == "__main__":
    sys.exit(main())
