# Changelog

All notable changes to the clients in this repository are recorded here. Every
package is versioned with the native release it pins, so a client version and a
native version are the same number.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
The native release every client drives is recorded in `pins/native.json`, and a
change of that pin is a client change of its own.

## 1.14.1 - 2026-12-24

The pin moves to native flashbrowse v1.14.1. No client surface changes: the
CLI flags, the MCP tool surface and the 41 conformance cases are what 1.14.0
shipped, and the regenerated spec differs from it only in the version stamp.

### Changed

- The pin is native v1.14.1, which fixes Firefox on Windows failing to start
  its content processes (a drained stdout pipe in the launcher), and carries
  the native release's own fixes to the shared fixture server, Firefox stderr
  on a navigate timeout, the release tag gate and CI queueing. Both clients
  now report 1.14.1 in the MCP initialize exchange.

## 1.14.0 - 2026-12-23

The Python and .NET clients now drive native flashbrowse v1.14.0, and the two
clients that moved to their own repositories are recorded here as part of this
release.

### Added

- The 1.14.0 opt-in flag is typed in both clients: `allow_link_local` on
  Python's `GlobalOptions` and `AllowLinkLocal` on .NET's
  `FlashbrowseOptions`. It renders joined as `--allow-link-local=true` or
  `=false`, the same shape as `--allow-file`. The native release keeps the
  flag closed by default: a link-local address is where a cloud instance
  publishes its own credentials.
- The .NET README samples are now compiled code: `clients/dotnet/samples`
  builds every documented block with the solution, and a test fails when a
  README block and that project drift apart.

### Changed

- The Python distribution is named `flashbrowse` on PyPI, so the install
  command is `pip install flashbrowse` and the wheel is
  `flashbrowse-1.14.0-py3-none-any.whl`. The rename landed before the first
  publish, so no released name changes under anyone. The console script keeps
  the name `flashbrowse-py`: a command called `flashbrowse` would collide with
  the native binary, which is installed separately. The import name and the
  cache directory are unchanged.
- The Go and PHP clients moved to their own repositories,
  [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) and
  [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php).
  Each carries its own source, pin, spec files and tools, so a reader of
  either repository needs nothing from this one. This repository holds the
  Python and .NET clients, and it writes and verifies the pin copies it owns.
- The .NET flag and tool matrices fail when they cannot enumerate their cases
  or when the published tool surface changes size, instead of reporting a
  green run of nothing.
- The .NET assembly identity is stated from `$(Version)`, so the package, the
  assembly and the version the MCP client announces are one number.

### Fixed

- Python: a request past `max_line_bytes` raises `FlashbrowseMcpError` in the
  call that built it instead of waiting out the request timeout and losing the
  connection, and the request cap is enforced separately from
  `max_response_line_bytes`.
- Python: an output limit stops the child the way a timeout already did, by
  escalating from `SIGTERM` to `SIGKILL`, and reports
  `FlashbrowseOutputLimitError` even when no timeout is configured.
- Python: a command that times out or overflows its output limit now stops the
  process group, so the browser it started is not left behind.
- Python: `close` no longer leaves a session id reserved as opening when the
  lock is held by another process.
- Python: a cache that cannot be written, a download that does not finish
  inside `download_timeout`, and a host without glibc each report their
  documented error type instead of a bare operating system error or a
  misleading message.
- .NET: both README samples compile. They opened with a `using` statement for
  a client that is not disposable, so the first line a reader copied failed.
- .NET: a session id is no longer wedged for the life of the process after an
  unreadable record, a lock held by another process, or a failed close.
- .NET: glibc is read from the C library the process already runs against, so
  a host without `ldd` on `PATH` can install the pinned release.
- .NET: cancelling a download surfaces as `OperationCanceledException` rather
  than a download failure.
- .NET: a bare `BinaryPath` is resolved on the client's own `PATH`, and a name
  that `PATH` does not hold is refused instead of being taken from the
  process's environment.
- .NET: a command that times out or overflows its output limit stops the whole
  process tree on POSIX too, not only the direct child.
- .NET: `LineLimitException` derives from `McpClientException` and reaches the
  caller, and the transport no longer keeps one bookkeeping entry per
  successful request.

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

[1.14.1]: https://github.com/nhrbuilds/flashbrowse-clients/releases/tag/v1.14.1
[1.14.0]: https://github.com/nhrbuilds/flashbrowse-clients/releases/tag/v1.14.0
[1.13.0]: https://github.com/nhrbuilds/flashbrowse-clients/releases/tag/v1.13.0
