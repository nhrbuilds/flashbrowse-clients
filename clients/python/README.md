# flashbrowse

Python client for [flashbrowse](https://github.com/nhrbuilds/flashbrowse): a
browser controller that returns a token-compressed accessibility tree with
numbered action ids, and an MCP server that exposes the same browser over stdio.

The package runs a native `flashbrowse` binary and finds one on the first
command: it looks for one you already have, and otherwise downloads the pinned
native release for your platform, verifies its size and SHA-256 against the
published release, and keeps a verified copy in your user cache. `pip install`
itself downloads no binary.

```python
from flashbrowse import Flashbrowse, OpenOptions

tree = Flashbrowse().open("example.com")
print(tree)
```

The package lives in the [flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients)
repository, beside the .NET client, which implements the same contract. The Go, PHP and
npm clients live in their own repositories.

## Install

```bash
pip install flashbrowse
```

The PyPI distribution is `flashbrowse`, the import name is `flashbrowse`, and
the console script is `flashbrowse-py`. The script keeps that name because a
command called `flashbrowse` would collide with the native binary, which is
installed separately.

Python 3.10 or newer, the lowest version the official `mcp` SDK installs on
(measured: mcp 2.3.0 on 3.10, with the whole suite green and zero skips). The
SDK is a hard dependency, so the MCP client is always available; everything else
is the standard library.


## Drive the CLI

```python
from flashbrowse import ActOptions, CloseOptions, DumpOptions, Flashbrowse, FlashbrowseOptions, OpenOptions

client = Flashbrowse(FlashbrowseOptions(engine="firefox"))     # flags for every command
tree = client.open("https://example.com", OpenOptions(session_id="demo"))
after = client.act(3, ActOptions(session_id="demo", action="fill", value="flashbrowse"))
markdown = client.dump("https://example.com", DumpOptions(format="markdown", min_words=50))
client.close(CloseOptions(session_id="demo"))
```

Every typed method returns stdout exactly as the binary wrote it, without
trimming or parsing. `run(args)` forwards any other command:

```python
print(client.run(["--version"]))          # "flashbrowse 1.14.1\n"
print(client.doctor(DoctorOptions(json=True)))
```

`spawn(args)` returns the `subprocess.Popen` for a command you want to drive
yourself, and `start_mcp()` starts the MCP server with piped stdio.

## Use the MCP server

The blocking client is what most scripts want:

```python
from flashbrowse import Flashbrowse

client = Flashbrowse()
with client.start_mcp_client() as mcp:
    print(mcp.negotiated_protocol_version)          # "2025-06-18"
    tools = mcp.list_tools()
    result = mcp.call_tool("browser_open", {"url": "example.com"})
    for item in result.content:
        print(item.text)
```

The same client without the wrapper is async, because MCP and the official SDK
are:

```python
import asyncio
from flashbrowse import Flashbrowse

async def main():
    async with await Flashbrowse().start_mcp_client_async() as mcp:
        tools = await mcp.list_tools()
        await mcp.notify("notifications/message", {"level": "info", "data": "hello"})

asyncio.run(main())
```

`MCPClient` (async) and `SyncMCPClient` (blocking) both expose `initialize`,
`list_tools`, `call_tool`, `notify`, and `close`, and both take
`McpClientOptions(request_timeout=125.0, initialize_timeout=20.0,
shutdown_timeout=5.0, max_line_bytes=1_048_576,
max_response_line_bytes=67_108_864)`. `max_line_bytes` bounds one request this
client sends and `max_response_line_bytes` one message the server sends back: a
request past its cap raises `FlashbrowseMcpError` in the call that built it,
before anything goes on the wire, and the connection stays usable. The native
server's own request cap is 1 MiB plus 64 KiB, so a larger client cap cannot
produce a request the server would accept.

## The binary

Resolution order, and how each step is verified:

1. `binary_path` (or `FLASHBROWSE_BIN`), used as given;
2. the managed copy in the cache, re-hashed against the pin before it runs;
3. `flashbrowse` on `PATH`, skipping an npm JavaScript shim;
4. the pinned archive for this platform: downloaded, checked against the
   published size and SHA-256, extracted, and the executable checked again.

The cache lives in `$XDG_CACHE_HOME/flashbrowse-py` (`%LOCALAPPDATA%` on
Windows) and can be moved with `cache_dir` or `FLASHBROWSE_PY_CACHE`. The
directory keeps that name so a cache written by an earlier install keeps
working; it is not the distribution name. The pin is
`pins/native.json` in the
[clients repository](https://github.com/nhrbuilds/flashbrowse-clients), the same
file every language client reads; it records the tag, the version, and each
platform's archive size and digests.

`client.resolve_binary()` reports what would run, `client.ensure_binary()`
installs the pin now, and `client.native_version` is the pinned native version.

A command started by `run` gets its own session on POSIX, so a timeout or an
output limit stops the whole tree it started, not only the direct child: a
browser left behind by a timed-out `open` would hold the pipe and keep the call
waiting. Both paths send `SIGTERM`, wait 250 ms, and then `SIGKILL`.

## Environment variables

The client reads these from its own process, and a value set on an option wins
over one set here.

| Variable | What it does | Default |
| --- | --- | --- |
| `FLASHBROWSE_BIN` | The native executable to run. It is step one of the resolution order. | unset |
| `FLASHBROWSE_PY_CACHE` | Where the managed binary and the verified copies live. `cache_dir` on the client wins. | `<user cache>/flashbrowse-py` |
| `FLASHBROWSE_DOWNLOAD_BASE_URL` | A mirror for the pinned archive. `download_base_url` on the client wins. | the GitHub release |
| `XDG_CACHE_HOME` | The base of the default cache on Linux and macOS. | `~/.cache` |
| `LOCALAPPDATA` | The base of the default cache on Windows. | `%USERPROFILE%\AppData\Local` |

The child process inherits this process's environment, then `FlashbrowseOptions.env`,
then `RunOptions.env`, in that order, so a per-call value is the one the native
command sees. Those variables are the native binary's own (`CHROME_PATH`,
`FIREFOX_PATH`, `FLASHBROWSE_ENGINE`, and the rest of its documented surface);
this client neither reads nor rewrites them.


## Options

| Method | Options |
| --- | --- |
| `open(url, OpenOptions)` | `session_id`, `cdp_url`, `bidi_url`, `user_data_dir`, tree flags |
| `act(action_id, ActOptions)` | `session_id` (required), `action`, `value`, `outline`, `auto_outline_tokens`, `section`, `page` |
| `dump(url, DumpOptions)` | `format`, `no_prune`, `strict`, `min_words`, tree flags |
| `bench(urls, BenchOptions)` | `geometry` |
| `setup(SetupOptions)` | `force`, `chrome` |
| `doctor(DoctorOptions)` | `json` |
| `stats(StatsOptions)` | `limit`, `json` |
| `update(UpdateOptions)` | `check` (a pip-managed install only checks) |
| `close(CloseOptions)` | `session_id` (required) |
| `start_mcp(McpOptions)` | `cdp_url`, `bidi_url`, `user_data_dir`, `storage_state_root`, `file_root` |

Tree flags (`OpenOptions`, `DumpOptions`) are `outline`, `auto_outline_tokens`,
`section`, `page`, `geometry`, `max_depth`, `target`, and `out`. A report that
was paged carries the cursor to pass back as `page`. Every method also takes
the process options `cwd`, `env`, `timeout`, and `max_output_bytes`.

The client itself takes `FlashbrowseOptions`: the global flags (`engine`,
`chrome_path`, `firefox_path`, `chrome_variant`, `wss_ca_file`, `wss_insecure`,
`text_only`, `full_render`, `resource_policy`, `stealth_profile`, `no_sandbox`,
`allow_file`, `allow_link_local`, `tree_format`, `verbose`, `log_format`) plus
`binary_path`, `cwd`, `env`, `cache_dir`, `download_base_url`, and
`download_timeout`.

`allow_file` and `allow_link_local` are the native release's two opt-ins for
what a page may reach: a `file://` URL, and a link-local or cloud metadata
address, which is where a cloud instance publishes its own credentials. Both
are closed by default, and setting either renders the flag joined
(`--allow-link-local=false`), so an explicit refusal stays explicit instead of
looking like an unset option.

## API reference

Everything below is exported from `flashbrowse`, and `from flashbrowse import *`
gives exactly this list.

| Name | What it is |
| --- | --- |
| `Flashbrowse` | The client. Its methods are the table under [Options](#options). |
| `FlashbrowseOptions`, `GlobalOptions` | The client's configuration: the global flags, `binary_path`, `cwd`, `env`, `cache_dir`, `download_base_url`, `download_timeout`. |
| `RunOptions`, `SpawnOptions` | Per-call process settings: `cwd`, `env`, `timeout`, `max_output_bytes`, and for a spawn the three stream switches and `inherit`. |
| `OpenOptions`, `ActOptions`, `DumpOptions`, `BenchOptions`, `SetupOptions`, `DoctorOptions`, `StatsOptions`, `UpdateOptions`, `CloseOptions`, `McpOptions` | One typed options class per command. |
| `OutlineOptions`, `TreeRenderOptions` | The tree flags the command options inherit: `outline`, `auto_outline_tokens`, `section`, and `geometry`, `max_depth`, `target`, `out`. |
| `McpClientOptions` | Timeouts and framing limits for a managed MCP client. |
| `MCPClient`, `SyncMCPClient` | The async and blocking MCP clients. Both expose `initialize`, `list_tools`, `call_tool`, `notify`, and `close`; the blocking one also has `start` and `closed`. |
| `NativePin`, `NativeAsset`, `load_pin`, `native_pin` | The pinned release: `load_pin()` returns it, `native_pin()` returns the same facts as a mapping, `pin.asset_for(os, arch)` picks a platform, and `pin.archive_url(asset)` is where that archive comes from. |
| `BrowserEngine`, `ResourcePolicy`, `StealthProfile`, `LogFormat`, `ChromeVariant`, `DumpFormat`, `TreeFormat`, `BrowserAction` | The accepted values of each constrained option, as `Literal` aliases. |
| `FlashbrowseError` and its subclasses | The failure surface, below. |
| `__version__` | The package version, and the client version sent on the MCP initialize exchange. |

`Flashbrowse` also has `resolve_binary()`, `ensure_binary()`, `native_version`,
`run(args)`, `spawn(args)`, `start_mcp()`, `start_mcp_client()`, and
`start_mcp_client_async()`. `run` and `spawn` take the argv list you would have
passed the binary, so a command this client has no typed method for still works.


## Errors

Every failure is a `FlashbrowseError` carrying `command` (the argv that ran),
`binary_path`, `exit_code`, `signal`, and `stderr`:

- `FlashbrowseBinaryError`, `FlashbrowseVerificationError`: resolution, download,
  or digest problems.
- `FlashbrowseTimeoutError`, `FlashbrowseOutputLimitError`: a command ran too long
  or wrote too much.
- `FlashbrowseSessionError`: an id was taken, a record was unreadable.
- `FlashbrowseMcpError` (with `code`, `method`, `data`, `stderr`) and
  `FlashbrowseMcpTimeoutError`: the protocol layer.
- `FlashbrowseDependencyError`: the MCP SDK could not be imported (a broken install).

The argv list is `command`, not `args`, because `BaseException.args` already
exists.

## The command line

`flashbrowse-py` forwards its arguments to the native CLI and exits with its
exit code, so it can be used anywhere `flashbrowse` is expected, including as an
MCP server entry:

```bash
flashbrowse-py --version
flashbrowse-py open example.com --session-id demo
```

`flashbrowse-py update` (without `--check`) is refused: the package owns the
binary.

## Troubleshooting

**`FlashbrowseBinaryError`: the pinned native release publishes no archive for
`linux/armv7`.** The pin covers Linux x86_64 and aarch64, macOS x86_64 and
aarch64, and Windows x86_64. Set `binary_path` or `FLASHBROWSE_BIN` to a build
for the host.

**`FlashbrowseVerificationError`: digest mismatch.** The archive or the cached
copy did not match the pin. A proxy that rewrites a download, or a cache entry
left by an older package version, produces this. Delete
`<cache>/flashbrowse-py/<version>/` and try again; the client re-downloads and
re-verifies.

**`FlashbrowseBinaryError`: the cache could not be written.** Point
`cache_dir` or `FLASHBROWSE_PY_CACHE` at a writable directory. The message
names the directory and the operating system's own reason.

**`FlashbrowseBinaryError`: the download did not finish in time.** The
`download_timeout` deadline covers the whole transfer, so a server that drips
bytes slowly is refused instead of holding the call open. Raise
`download_timeout` on a slow link.

**A command times out or returns nothing.** Set `timeout` on the call's options
and `verbose=True` on the client: the native binary writes its logs to standard
error, and the client puts the tail of that stream in the error's `stderr`.
`FlashbrowseMcpError.stderr` carries the same tail for a protocol failure.

**`update` is refused.** `flashbrowse-py update` without `--check` exits 1 by
design: the package owns the binary, so the package version is what moves you to
a newer native release. `update --check` reports the release channel without
changing anything.

**`FlashbrowseDependencyError`: the MCP SDK could not be imported.** The
install is broken; `pip install --force-reinstall flashbrowse` restores it.

**A session id is refused.** `close` and `act` need an id, and the native CLI
accepts `[A-Za-z0-9_-]{1,64}`. An id outside that set is passed through
untouched and not managed, so a second open does not see the first.


## Tests and the spec

The repository this package lives in holds `spec/`, generated from the binary
itself: `spec/cli-flags.json` (every flag and its values),
`spec/tool-surface.json` (every MCP tool and its schema), and
`spec/conformance.json`, the behaviour list every language client must pass.

The suite is 926 cases and runs offline in about 50 seconds:

| Suite | Cases | What it holds |
| --- | --- | --- |
| `test_flag_matrix.py` | 506 | every flag of every command: set, unset, spaced, dash-led, empty, negative, every documented enum value, every rejected one |
| `test_tool_surface.py` | 204 | all 25 tools: names, descriptions, schemas, required properties, argument round-trip |
| `test_faults.py` | 54 | a binary, an archive and a server that misbehave on demand |
| `test_conformance.py` | 43 | the 41 cases of `spec/conformance.json`, plus the completeness check |
| `test_errors.py` | 34 | every error type, its fields, and the hierarchy |
| `test_option_semantics.py` | 30 | unset against zero, empty and false |
| `test_session_unit.py` | 17 | records, locks, liveness, attached tabs |
| `test_framing.py` | 15 | partial lines, CRLF, blank lines, split UTF-8, unknown ids |
| `test_lifecycle.py` | 12 | repeated cycles, double close, close mid-request, leaks |
| `test_args.py` | 8 | the argument builders and the declared floor |
| `test_flag_parity.py` | 3 | the typed API covers the spec's flags |

```bash
pytest                                                     # 924 passed, 2 skipped without a binary
FLASHBROWSE_REQUIRE_TEST_DEPS=1 FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse pytest   # 926 passed, 0 skipped
```

## Clients for other languages

flashbrowse has a client for each of these ecosystems. They share one contract,
`spec/conformance.json`, and one pin scheme, and each is a package of its own.

| Language | Install | Repository |
| --- | --- | --- |
| JavaScript and TypeScript | `npm install @nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-js](https://github.com/nhrbuilds/flashbrowse-js) |
| Go | `go get github.com/nhrbuilds/flashbrowse-go` | [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) |
| Python | `pip install flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) (this repository) |
| .NET | `dotnet add package Flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) |
| PHP | `composer require nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php) |

The native project is [nhrbuilds/flashbrowse](https://github.com/nhrbuilds/flashbrowse):
the Rust browser controller and MCP server every client here drives.

## License

Apache-2.0. The wheel and the sdist both carry the license text: `LICENSE`
ships inside each distribution and the metadata records it as `License-File`.
