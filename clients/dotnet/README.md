# The .NET client

`Flashbrowse` is the .NET client for [flashbrowse](https://github.com/nhrbuilds/flashbrowse):
a package that finds, verifies, and if necessary installs the native executable,
drives its CLI through typed calls, keeps persistent sessions honest, and speaks
MCP over stdio through the official C# SDK.

It pins native **v1.14.1** and targets **net8.0**.

```csharp
using Flashbrowse;

FlashbrowseClient client = new();
string tree = await client.OpenAsync("example.com");
Console.WriteLine(tree);

await using FlashbrowseMcpClient mcp = await client.StartMcpClientAsync();
Console.WriteLine($"negotiated {mcp.ProtocolVersion} with {mcp.ServerName} {mcp.ServerVersion}");
foreach (var tool in await mcp.ListToolsAsync())
{
    Console.WriteLine(tool.Name);
}
```

The package lives in the [flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients)
repository, beside the Python client, which implements the same contract. The Go, PHP and
npm clients live in their own repositories.

## The three projects

| Project | Package | What it is |
| --- | --- | --- |
| `src/Flashbrowse` | `Flashbrowse` | the client: resolution, the CLI, sessions, the MCP client |
| `src/Flashbrowse.Tool` | `Flashbrowse.Tool` | the `flashbrowse-dotnet` command, a passthrough to the native CLI |
| `tests/Flashbrowse.Tests` | not published | the suite, including every case of `spec/conformance.json` |

```bash
cd clients/dotnet
dotnet build
dotnet test                       # the whole suite
dotnet pack  -c Release -o nupkgs # both packages
dotnet tool install --add-source nupkgs Flashbrowse.Tool --version 1.14.1
flashbrowse-dotnet --version      # prints the pinned native release's version
```

## Optional values

The native CLI tells `--section` from `--section=`, so "this option is unset" and
"this option is set to the empty string" have to stay distinct. A nullable value
type cannot carry that for strings, where `null` already means unset, so every
optional field is an `Option<T>`:

```csharp
string? maybeNull = null;
OpenOptions options = new()
{
    Section = "intro",          // --section intro
    Out = "",                   // --out=          (a value that would read as nothing)
    MaxDepth = 3,               // --max-depth 3
    Target = default,           // nothing at all
    Page = 40,                  // --page 40, the cursor a paged report returned
    SessionId = maybeNull,      // unset when null, set when not
};
```

`Option<T>` is a small readonly struct with `HasValue`, `Value`, `TryGet`,
`Option.Of(value)`, `Options.Set(value)`, and an implicit conversion from `T` so
ordinary assignment reads naturally. Assigning `null` is unset.

Sets of values the binary constrains (engines, formats, actions, and so on) are
C# enums. A value outside the enum cannot be written by accident, and a cast
that produces one is refused before anything is spawned, with every accepted
value named in the message.

## Errors

Every failure derives from `FlashbrowseException`, which carries the command,
the executable, the exit code, the signal this client sent to end the child, and
the tail of standard error:

| Type | Raised when |
| --- | --- |
| `FlashbrowseException` | a command exited non-zero or was signalled |
| `BinaryNotFoundException` | no executable could be found, or it is a JavaScript shim |
| `VerificationException` | an archive or a cached copy did not match the pin |
| `CommandTimeoutException` | a command ran past its timeout |
| `OutputLimitException` | a command wrote past its output limit |
| `SessionException` | a session record, lock, or attached tab could not be handled |
| `DependencyException` | a step needed a directory or file it could not use |
| `McpClientException` | a JSON-RPC failure, carrying `Code`, `Method`, and `ErrorData` |
| `McpTimeoutException` | an MCP request or handshake ran past its timeout |

Cancelling a `CancellationToken` ends the child and surfaces the cancellation as
`OperationCanceledException`, which is what .NET callers expect.

## Where the executable comes from

In this order, and the first one that answers wins:

1. `FlashbrowseOptions.BinaryPath`, or `FLASHBROWSE_BIN`;
2. a managed copy in the cache, re-hashed against the pin's `binary_sha256`, and
   deleted rather than run when it does not match;
3. `flashbrowse` on `PATH`, refusing an npm JavaScript shim;
4. the pinned archive for this platform: downloaded while its length and SHA-256
   are checked, refused on either mismatch, extracted, its executable re-hashed,
   and installed atomically before it is ever run.

The cache is `FlashbrowseOptions.CacheDirectory`, then
`FLASHBROWSE_DOTNET_CACHE`, then `<local application data>/flashbrowse-dotnet`.
A mirror is `FlashbrowseOptions.DownloadBaseUrl` or
`FLASHBROWSE_DOWNLOAD_BASE_URL`.

## Environment variables

A value set on `FlashbrowseOptions` wins over one read from the environment.

| Variable | What it does | Default |
| --- | --- | --- |
| `FLASHBROWSE_BIN` | The executable to run. It is step one of the resolution order. | unset |
| `FLASHBROWSE_DOTNET_CACHE` | Where the managed binary and its verified copies live. `CacheDirectory` wins. | `<local application data>/flashbrowse-dotnet` |
| `FLASHBROWSE_DOWNLOAD_BASE_URL` | A mirror for the pinned archive. `DownloadBaseUrl` wins. | the GitHub release |
| `XDG_CACHE_HOME` | The base of the default cache on Linux and macOS. | `~/.cache` |
| `LOCALAPPDATA` | The same on Windows. | `%USERPROFILE%\AppData\Local` |

`FlashbrowseOptions.Environment` is overlaid on this process's environment for
every command, and `RunOptions.Environment` for one command. The native binary's
own variables (`CHROME_PATH`, `FIREFOX_PATH`, `FLASHBROWSE_ENGINE`, and the rest)
pass through untouched.


## Sessions

`open` with a session id keeps a browser and its tab alive, so an id the CLI
accepts (`[A-Za-z0-9_-]{1,64}`) is managed here too: the record the CLI writes,
`<local app data>/flashbrowse/sessions/<id>.json` (`$XDG_CACHE_HOME` or
`~/.cache` on Linux and macOS, `%LOCALAPPDATA%` on Windows), is re-read, a live
one refuses a second open, a lock left by a dead process is stolen, and a lock
this client holds is restamped so a slow open is never stolen from it. `close`
first closes the tab an attached session points at, then asks the CLI to remove
the record. `CacheDirectory` moves the managed binary, not these records: the
CLI decides where they live, and `FlashbrowseOptions.Environment` is how a test
moves them.

## MCP

`StartMcpClientAsync` starts `flashbrowse mcp`, asks for protocol revision
`2025-06-18`, and hands the connection to the official C# SDK. Around it this
client adds what the SDK leaves to a caller: a byte limit on every line in both
directions, the tail of the server's standard error on every failure, bounded
request, initialize, and shutdown timeouts, an idempotent `CloseAsync`, and the
server's own JSON-RPC code, message, and data on a failure. A server that refuses
the pinned revision is retried once with the SDK's own negotiation, and the
server's refusal is what a caller sees if that also fails.

Every list, call, and notification takes a `CancellationToken`; requests are
additionally bounded by `McpClientOptions.RequestTimeout`.

## API reference

| Name | What it is |
| --- | --- |
| `FlashbrowseClient` | The client. `OpenAsync`, `ActAsync`, `DumpAsync`, `BenchAsync`, `SetupAsync`, `DoctorAsync`, `StatsAsync`, `UpdateAsync`, `CloseAsync`, and the `RunAsync`, `Spawn`, `SpawnAsync`, `StartMcp`, `StartMcpAsync`, and `StartMcpClientAsync` methods that reach the rest of the CLI. |
| `FlashbrowseClient.Options`, `FlashbrowseClient.Pin` | The configuration it was built with, and the pinned release it drives. |
| `FlashbrowseClient.ResolveBinaryAsync`, `EnsureBinaryAsync` | What would run, and installing the pin now. |
| `FlashbrowseOptions` | The global flags plus `BinaryPath`, `CacheDirectory`, `DownloadBaseUrl`, `DownloadTimeout`, `WorkingDirectory`, `Environment`, and `Pin`. |
| `RunOptions`, `SpawnOptions` | Per-call process settings, including the timeout, the output limit, and whether a spawn inherits this process's streams. |
| `OpenOptions`, `ActOptions`, `DumpOptions`, `BenchOptions`, `OutlineOptions`, `TreeOptions`, `SetupOptions`, `DoctorOptions`, `StatsOptions`, `UpdateOptions`, `CloseOptions`, `McpOptions` | One typed options class per command, and the tree settings they share. |
| `Option<T>`, `Options.Set` | The value type that keeps "unset" apart from "set to the default": `HasValue`, `Value`, `TryGet`, `Option.Of`, `Option<T>.Unset`. |
| `FlashbrowseMcpClient` | The MCP client: `ProtocolVersion`, `ServerName`, `ServerVersion`, `Pid`, `StderrTail`, `ListToolsAsync`, `ListToolsPageAsync`, `CallToolAsync`, `NotifyAsync`, `CloseAsync`, and `IAsyncDisposable`. |
| `ChildProcess` | A running child: `Arguments`, `ExecutablePath`, `Pid`, `StandardInput`, `StandardOutput`, `StandardError`, `Inherited`, `ExitCode`, `WaitForExitAsync`, `Terminate`, `Kill`, and `IAsyncDisposable`. |
| `Pin`, `Asset` | The pinned release and one of its platform archives. |
| `Engine`, `ChromeVariant`, `ResourcePolicy`, `StealthProfile`, `LogFormat`, `TreeFormat`, `DumpFormat`, `BrowserAction` | The accepted values of each constrained option, as enums. |
| `FlashbrowseException` and its subclasses | The failure surface, above. |

Every public member carries XML documentation, the build fails on a missing one,
and the package ships the generated `Flashbrowse.xml`, so an editor shows that
documentation at the call site.


## What this client deliberately does not do

- It never holds a browser of its own: it drives the binary, which owns the
  browser and the tab.
- `update` only forwards `--check`. A client that installed the binary owns it,
  so a self-update would replace it with a copy this package does not know
  about; the package version is what moves you to a newer native release.
- There is no daemon socket, no `--text-only` compatibility shim, and no HTTP
  transport for MCP.

## Troubleshooting

**`BinaryNotFoundException`.** No executable was found, or the one on `PATH` is
a JavaScript shim this client refuses to run. Set `FlashbrowseOptions.BinaryPath`
or `FLASHBROWSE_BIN`, or install the native release for the platform.

**`VerificationException`.** The archive or the cached copy did not match the
pin. A cached copy that fails its digest is deleted rather than run, so the next
call re-downloads; a mirror that rewrites bytes keeps failing, which is the
point of the check.

**`DependencyException` on the cache.** Point `CacheDirectory` or
`FLASHBROWSE_DOTNET_CACHE` at a directory the process may write.

**`OperationCanceledException` from a first call.** A `CancellationToken` that
fires during a download, a command, or an MCP request ends that call with the
cancellation it was given, not with a download or protocol failure.

**A command has no output and no error.** `dotnet test` and a console host
swallow nothing, but a caller that reads `RunAsync` gets standard output only.
Pass `RunOptions.Verbose` through the client's global flags to ask the binary
for its own logs, and read `FlashbrowseException.StderrTail` for the tail of
standard error on a failure.

**`McpTimeoutException` or a handshake that never completes.** `McpClientOptions`
sets `RequestTimeout`, `InitializeTimeout`, and `ShutdownTimeout` separately. A
server that refuses the pinned revision is retried once with the SDK's own
negotiation; if that also fails, the server's own refusal is what the caller
sees.

**`LineLimitException`.** A message passed a configured cap: the server's reply
exceeded `McpClientOptions.MaxResponseLineBytes`, or this client's own request
exceeded `MaxLineBytes` (`IsRequest` says which). It derives from
`McpClientException`, so one handler covers it. Raise the cap deliberately, or
treat the peer as misbehaving: the limit exists so a peer cannot grow this
process's memory without bound.

**`update` is refused.** `UpdateAsync` without `UpdateOptions.Check` throws: the
package owns the binary, so the package version is what moves you to a newer
native release.


## The suite

521 cases, offline except for the cases marked as needing the release, in about
fifty seconds:

```bash
dotnet test                                                        # 510 passed, 11 skipped without a binary
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse dotnet test           # 519 passed, 2 skipped without the download
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse \
  FLASHBROWSE_INTEGRATION_DOWNLOAD=1 dotnet test                   # 521 passed, 0 skipped
```

Without a binary the cases that need one skip rather than fail, and
`FLASHBROWSE_REQUIRE_TEST_DEPS=1` turns each of those skips into a failure,
which is what CI sets.

| Source | Cases |
| --- | --- |
| `spec/conformance.json`, one case per entry and the contract check | 42 |
| the flag matrix over `spec/cli-flags.json` | 196 |
| the tool matrix over `spec/tool-surface.json` | 51 |
| protocol framing, from a scripted server | 22 |
| the process surface: exit codes, limits, signals, streams | 29 |
| option values: empty, zero, negative, spaces | 30 |
| sessions: ids, records, locks, attached tabs | 42 |
| binary resolution and installation | 26 |
| platform names, versions, pin parsing | 26 |
| the failure surface, type by type | 11 |
| lifecycle, including a leak check for child processes | 10 |
| the published release, end to end | 9 |

`FLASHBROWSE_REQUIRE_TEST_DEPS=1` turns a missing binary or a skipped download
case into a failure, which is what CI sets.

## Clients for other languages

flashbrowse has a client for each of these ecosystems. They share one contract,
`spec/conformance.json`, and one pin scheme, and each is a package of its own.

| Language | Install | Repository |
| --- | --- | --- |
| JavaScript and TypeScript | `npm install @nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-js](https://github.com/nhrbuilds/flashbrowse-js) |
| Go | `go get github.com/nhrbuilds/flashbrowse-go` | [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) |
| Python | `pip install flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) |
| .NET | `dotnet add package Flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) (this repository) |
| PHP | `composer require nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php) |

The native project is [nhrbuilds/flashbrowse](https://github.com/nhrbuilds/flashbrowse):
the Rust browser controller and MCP server every client here drives.

## License

Apache-2.0, declared as `PackageLicenseExpression`. Both packages also carry
the text as `LICENSE` at the package root, so a consumer offline still has it.
