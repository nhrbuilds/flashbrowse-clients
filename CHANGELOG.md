# Changelog

All notable changes to the clients in this repository are recorded here. Every
package is versioned with the native release it pins, so a client version and a
native version are the same number.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
The native release every client drives is recorded in `pins/native.json`, and a
change of that pin is a client change of its own.

## Unreleased

### Changed

- The Python distribution is named `flashbrowse` on PyPI, so the install command
  is `pip install flashbrowse` and the wheel is
  `flashbrowse-1.13.0-py3-none-any.whl`. The rename landed before the first
  publish, so no released name changes under anyone. The console script keeps
  the name `flashbrowse-py`: a command called `flashbrowse` would collide with
  the native binary, which is installed separately. The import name and the
  cache directory are unchanged.
- The Go and PHP clients moved to their own repositories,
  [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) and
  [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php), at
  v1.13.0. Each carries its own source, pin, spec files and tools, so a reader
  of either repository needs nothing from this one. This repository now holds
  the Python and .NET clients, and it writes and verifies the pin copies it
  owns.

### Removed

- `clients/go` and `clients/php`, with their sections in this changelog's
  1.13.0 entry left as the record of that release, and their CI jobs. The Go
  module is `github.com/nhrbuilds/flashbrowse-go` at the root of its
  repository, and the Composer package is `nhrbuilds/flashbrowse`.

## 1.13.0 - 2026-12-20

The first release of all four clients, pinning native flashbrowse v1.13.0.

### Added

- Python client `flashbrowse-py` 1.13.0: typed CLI calls, an official-SDK MCP
  client in blocking and async form, verified binary resolution, and session
  management.
- Go client `github.com/nhrbuilds/flashbrowse-clients/clients/go` v1.13.0: the
  same surface in Go, with a context on every call, a standard-library process
  layer, and a `flashbrowse-go` command.
- .NET client `Flashbrowse` 1.13.0 and tool `Flashbrowse.Tool` 1.13.0: the same
  surface for `net8.0`, with an official-SDK MCP client and a
  `flashbrowse-dotnet` command.
- PHP client `nhrbuilds/flashbrowse-client` 1.13.0: the same surface for PHP 8.2
  and newer, with a hand written MCP stdio client and a `flashbrowse-php`
  command.
- The shared contract in `spec/`: the CLI flag surface, the MCP tool surface,
  and the 41 conformance cases every client implements.
- The shared pin in `pins/native.json`, with a byte-identical copy inside each
  client and `tools/sync_pins.py` to keep the four copies together.
- `page` on each client's outline options, and `--page` in the CLI calls they
  build: a paged report returns a cursor, and that cursor reads the next page
  of the same tree.

### Changed

- The pin moved from native v1.12.2 to v1.13.0. Every digest in `pins/native.json`
  was read from the published release and checked against the bytes that
  arrived, and the four client copies were written from that one source.
- `auto_outline_tokens` is a ladder in the native release: the compact grammar
  first, then the tree without optional annotations, then a page of whole
  subtrees with a cursor, then the outline, with the rung named in
  `truncated_by`. The clients pass the option through unchanged; the generated
  tool surface carries the new description.
- `spec/cli-flags.*` and `spec/tool-surface.*` were regenerated from the 1.13.0
  binary: the flag surface gained `--page` on `open`, `act` and `dump`, and the
  tool surface gained the `page` argument on nine tools (`browser_open`,
  `browser_act`, `browser_mouse`, `browser_snapshot`, `browser_tabs`,
  `browser_upload`, `browser_fill_form`, `browser_navigate`,
  `browser_wait_for`) and the new `auto_outline_tokens` description.
- Each client reports 1.13.0 as its implementation version in the MCP
  initialize exchange. The Go client previously sent an empty version.

[1.13.0]: https://github.com/nhrbuilds/flashbrowse-clients/releases/tag/v1.13.0
