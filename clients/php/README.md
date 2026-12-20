# flashbrowse-client for PHP

Drive [flashbrowse](https://github.com/nhrbuilds/flashbrowse), the native browser
controller that turns a page's accessibility tree into action-oriented text, from
PHP. The package finds the native executable, verifies it against the pinned
release, runs it with typed options, keeps persistent sessions, and speaks the
Model Context Protocol over its standard streams.

```bash
composer require nhrbuilds/flashbrowse-client
```

```php
use Nhrbuilds\Flashbrowse\Flashbrowse;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;

$flashbrowse = new Flashbrowse();
echo $flashbrowse->open('example.com');
```

The first call downloads the pinned release for this platform (v1.13.0), checks
its length and SHA-256 while it streams, extracts the executable, hashes the
executable, and installs it under the user's cache directory. Every later call
re-hashes that copy before running it.

The package lives in the [flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients)
repository, beside the Python, Go, .NET, and PHP clients that implement the same
contract.

## The surface

| Method | What it does |
| --- | --- |
| `spawn(array $args, ?SpawnOptions)` | starts one command with piped streams, for a caller that speaks its own protocol |
| `run(array $args, ?RunOptions)` | runs one command and returns stdout exactly as written |
| `open(string $url, ?OpenOptions)` | renders a page's action tree |
| `act(int $actionId, ActOptions)` | performs one action in a session and returns the refreshed tree |
| `dump(string $url, ?DumpOptions)` | extracts markdown, an accessibility tree, raw text, or a fidelity report |
| `bench(array $urls, ?BenchOptions)` | runs the token and latency benchmark |
| `setup(?SetupOptions)` | downloads a managed Chrome for Testing |
| `doctor(?DoctorOptions)` | diagnoses the environment |
| `stats(?StatsOptions)` | reads the aggregated metrics |
| `update(?UpdateOptions)` | checks the release channel, and only checks |
| `close(CloseOptions\|string)` | stops a persistent session |
| `startMcp(?McpOptions)` | starts the MCP server, returning the process |
| `startMcpClient(?McpOptions, ?McpClientOptions)` | starts the MCP server and completes the handshake |
| `resolveBinary()` | the executable a command would run, installing it if needed |
| `ensureBinary()` | downloads, verifies, and installs the pinned release |
| `pin()` | the native release this package drives |
| `nativeVersion()` | that release's version, without the tag's `v` |

`bin/flashbrowse-php` is a passthrough: `flashbrowse-php mcp` is a usable MCP
server entry point, `flashbrowse-php open example.com` prints what the native
command prints, and the exit code is the child's.

## Options, and what "unset" means

Every flag of the native CLI is a typed option. There are no string-array
options and no `--flag=value` strings to assemble.

PHP collapses more values than most languages do: `''`, `'0'`, `0` and `false`
are all falsy, and `null` is what an omitted argument holds. This package makes
the distinction explicit:

- **Unset is `null`, and nothing else is.** A value that is set always renders,
  even when it is `''`, `0`, `'0'` or `false`. Every renderer tests
  `!== null` and never truthiness, so `maxDepth: 0`, `minWords: 0`,
  `section: ''` and `out: ''` all reach the binary.
- **An explicit boolean is always joined.** `noSandbox: false` and
  `allowFile: false` render `--no-sandbox=false` and `--allow-file=false`,
  because the whole point of those two flags is that an explicit false reaches
  the browser. Leaving them `null` renders nothing at all.
- **A value that could read as a flag is joined too.** `''` or a value starting
  with `-` renders as `--flag=value`; anything else is two argv entries. The
  child is started from an argv array and never through a shell, so a value with
  a space stays one argument.
- **A constrained value is checked before anything is spawned.** `engine`,
  `chrome-variant`, `resource-policy`, `stealth-profile`, `log-format`,
  `tree-format`, the dump `format` and the `act` action each accept their enum or
  a plain string; an unusable string raises `\ValueError` naming every value the
  binary does accept. `\ValueError` is PHP's own type for an unusable value.

```php
use Nhrbuilds\Flashbrowse\Engine;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\OutlineOptions;
use Nhrbuilds\Flashbrowse\Options\TreeOptions;

$tree = $flashbrowse->open('https://news.ycombinator.com/', new OpenOptions(
    sessionId: 'news',
    tree: new TreeOptions(
        maxDepth: 3,
        outline: new OutlineOptions(outline: true, section: 'main'),
    ),
));

// The cursor a paged report returned reads the next page of the same tree.
$next = $flashbrowse->open('https://news.ycombinator.com/', new OpenOptions(
    sessionId: 'news',
    tree: new TreeOptions(outline: new OutlineOptions(page: 1200)),
));

$flashbrowse->act(4, new ActOptions(sessionId: 'news', action: 'click'));
```

Global flags (`engine`, `chromePath`, `noSandbox`, ...) live on `ClientOptions`
and go before the command word on every command the client runs.

## MCP over stdio

PHP has no official MCP SDK, so this package implements the protocol itself:
JSON-RPC 2.0 over newline-delimited standard input and output.

- The `initialize` handshake asks for **2025-06-18**, the revision the pinned
  server negotiates. A server that refuses it with a JSON-RPC error is asked
  again with the next revision in the chain (`2025-03-26`, then `2024-11-05`),
  and the negotiated revision is what `protocolVersion()` reports. A timeout or a
  framing failure is reported as itself, never retried.
- `tools/list` follows `nextCursor` until the server stops sending one, and
  stops on a cursor that repeats.
- `tools/call` returns the server's result unchanged, including a result that
  carries `isError: true`.
- A line limit applies in **both** directions: 1 MiB out, 64 MiB in by default.
  An oversized request is refused before it is written; an oversized response
  fails the connection instead of being buffered whole.
- Request, initialize, and shutdown timeouts are separate, and a request that
  times out leaves the connection usable: the late answer is dropped by id.
- Standard error is drained in the same wait loop as standard output, because
  the server logs there and a pipe nobody reads blocks it.
- A server request is answered with `-32601` rather than left waiting; a
  response to an id this client never sent, a second answer to a request it
  already completed, and a response with no id at all are all recorded and
  ignored.

```php
$mcp = $flashbrowse->startMcpClient();
try {
    echo $mcp->protocolVersion(), "\n";             // 2025-06-18
    foreach ($mcp->listTools() as $tool) {
        echo $tool->name, ': ', $tool->description, "\n";
    }
    $tree = $mcp->callTool('browser_open', ['url' => 'example.com']);
    echo $tree['content'][0]['text'];
} finally {
    $mcp->close();
}
```

### The transport, honestly

**PHP's request-scoped model makes a stdio subprocess expensive.** A web request
in PHP-FPM is one script run with no shared memory between requests, so the
`flashbrowse mcp` process this client starts lives for exactly as long as that
request: every request pays the process start, the handshake, and the shutdown,
and nothing survives to the next one. Under PHP-FPM with a two second budget, that
is a real cost. It is fine for a CLI script, a queue worker, or a long-running
`php -S`/Workerman/Swoole process that keeps one client alive across calls.

What this client does today, so you can plan around it:

- one MCP server process per `startMcpClient()` call, closed by `close()`;
- one request at a time on that process (JSON-RPC over one pipe, synchronously);
- no connection reuse across requests, because there is nothing in PHP to reuse
  it with.

A native HTTP transport is the planned answer, and it is **not available yet**:
neither this package nor flashbrowse v1.13.0 exposes one, so there is nothing to
call. Until there is, keep one client alive inside a long-running worker when the
per-request cost matters, or use the CLI methods, which are one process per call
by design.

## Persistent sessions

`open` with a `sessionId` keeps the browser and its tab alive, and `act` and
`close` re-attach to it. The client mirrors the CLI's bookkeeping instead of
inventing its own:

- records live where the CLI puts them: `$XDG_CACHE_HOME/flashbrowse/sessions/<id>.json`
  (or `~/.cache/flashbrowse/...`), `%LOCALAPPDATA%\flashbrowse` on Windows;
- an id outside `[A-Za-z0-9_-]{1,64}` is passed through untouched and not managed;
- an open takes an exclusive lock next to the record, steals one whose owner is
  gone, and restamps its own while the command runs (PHP has no background
  thread, so the restamp happens in the reader loop, twice a second);
- a record that exists but cannot be read is an error naming the file, never an
  absent session;
- `close` asks an attached session's loopback DevTools endpoint to close its tab
  before asking the CLI to remove the record. A record pointing at a remote or
  `wss://` endpoint is left to the native `close`, which removes the record but
  cannot end the tab.

## Environment variables

A value passed to `ClientOptions` wins over one set here.

| Variable | What it does | Default |
| --- | --- | --- |
| `FLASHBROWSE_BIN` | The native executable to run. `binaryPath` on the client wins. | unset |
| `FLASHBROWSE_PHP_CACHE` | Where the managed binary and its verified copies live. `cacheDir` wins. | `<user cache>/flashbrowse-php` |
| `FLASHBROWSE_DOWNLOAD_BASE_URL` | A mirror for the pinned archive. `downloadBaseUrl` wins. | the GitHub release |
| `FLASHBROWSE_PHP_PLATFORM` | Moves the platform the client thinks it is on, for testing the macOS and Windows paths from Linux. | the host |
| `XDG_CACHE_HOME` | The base of the default cache on Linux and macOS. | `~/.cache` |
| `LOCALAPPDATA` | The base of the default cache on Windows. | `%USERPROFILE%\AppData\Local` |

`ClientOptions` also takes an environment map, which is overlaid on the current
process for every command the client runs, and `RunOptions` takes one for a
single command. The native binary's own variables (`CHROME_PATH`,
`FIREFOX_PATH`, `FLASHBROWSE_ENGINE`, and the rest) pass through untouched.

The suite reads `FLASHBROWSE_TEST_BINARY`, `FLASHBROWSE_REQUIRE_TEST_DEPS`,
`FLASHBROWSE_INTEGRATION_DOWNLOAD`, and `FLASHBROWSE_INTEGRATION_PAGE`. They
configure the suite only.


## Failures

Every failure is a `FlashbrowseException` carrying `command`, `binaryPath`,
`exitCode`, `signal`, the tail of `stderr` (the last 4000 bytes, marked when
earlier output was dropped), and `output`: what the command wrote to standard
output before it failed. That last one matters for the diagnostics, because
`doctor`, `stats` and `close` print their answer and *then* exit non-zero when
something is wrong; without it a caller would have to throw the answer away. The kinds are `BinaryException`,
`VerificationException`, `TimeoutException`, `OutputLimitException`,
`SessionException`, `DependencyException`, `McpException` (`errorCode`, `method`,
`data`) and `McpTimeoutException`.

```php
try {
    $flashbrowse->open('example.com');
} catch (\Nhrbuilds\Flashbrowse\Exception\TimeoutException $timeout) {
    error_log($timeout->summary());
} catch (\Nhrbuilds\Flashbrowse\Exception\FlashbrowseException $failure) {
    error_log($failure->summary());          // command, exit code, stderr
}
```

An MCP error code is not called `code`, because every PHP throwable already owns
that name: it is `errorCode`, and `getCode()` returns it as an integer.

## Binary resolution

1. the configured `binaryPath`, or `FLASHBROWSE_BIN` (the configured path wins);
2. the managed copy in the cache, re-hashed against the pin before **every** run;
3. `flashbrowse` on `PATH`, skipping a non-executable file and refusing an npm
   JavaScript shim by name, with both remedies in the message;
4. the pinned archive: length and SHA-256 checked while streaming, extracted,
   the executable hashed, installed atomically, and hashed again.

The executable is checked before it is started, not after: a missing file or one
without the execute bit is named as such, instead of surfacing as the exit code a
fork happened to produce (PHP before 8.3 turns both into a child that exits 127).

An archive the host cannot use is refused with the reason: a Linux asset whose
`min_glibc` is newer than the host's names both versions, and an os/arch the pin
publishes nothing for names both. On Windows the executable is `flashbrowse.exe`,
the archive is a zip, and the cache lives under `%LOCALAPPDATA%`.

`FLASHBROWSE_PHP_CACHE` moves the cache, `FLASHBROWSE_DOWNLOAD_BASE_URL` points the
download at a mirror, and `FLASHBROWSE_PHP_PLATFORM=windows/x86_64` moves the
platform the client thinks it is on, which exists so the macOS and Windows paths
can be tested from Linux.

## Dependencies, and why

The package needs PHP 8.2 or newer, `ext-json`, and `ext-zlib`. That is all.
`ext-curl` is used when it is loaded and the http stream wrapper is the fallback,
so a plain PHP install can still install the release. `ext-posix` (usually
present) lets the client end a browser a stopped command left behind; without it
only the direct child is signalled. That search reads `/proc` on Linux, so it
works in a container that carries no `ps`. `ext-pcntl` is optional, and only the console
script uses it, to forward an interrupt.

Archives are read without `ext-zip` and without `PharData`: the tar reader is
here because `PharData` refuses a gzip stream whose file name does not end in
`.tar.gz`, and the zip reader is here because `ext-zip` is not part of a default
install. Both are a few dozen lines over zlib.

## The suite

```bash
composer install
vendor/bin/phpunit                        # 865 cases, about 17 s, offline
```

The floor is PHP 8.2, and the suite is verified on exactly 8.2 as well as on 8.3.
The floor is the interesting one: a function that only exists in a newer PHP is
invisible to a run on a newer PHP.

```bash
docker run --rm -v "$PWD/../..:/repo" -w /repo/clients/php php:8.2-cli sh -c \
  'apt-get update -qq && apt-get install -y -qq python3 && php vendor/bin/phpunit'
```

`python3` is needed only by the two cases that re-run the repository's spec
generator against the binary.

| Source | Cases | What a failure means |
| --- | --- | --- |
| `spec/conformance.json`, one case each | 42 | a shared contract case broke, or the contract gained one with no test |
| the flag matrix over `spec/cli-flags.json` | 441 | a flag is not reachable, is sent when nothing asked for it, carries the wrong value, or sits on the wrong side of the command word |
| option semantics | 97 | unset, empty, zero, false and a dash-led value collapse into each other |
| the tool surface over `spec/tool-surface.json` | 78 | a tool lost its name, description, schema or required properties, or an argument does not round-trip |
| fault injection and process behaviour | 26 | an exit code, a signal, an output limit, a timeout, a descendant, or a child that ignores SIGTERM is mishandled |
| the MCP client | 39 | the handshake, paging, framing, timeouts or error mapping breaks |
| persistent sessions | 37 | a record, a lock, or an attached tab is mishandled |
| binary resolution, archives and the pin | 48 | the chain, the verifier, the archive readers or the pin drift |
| failures and lifecycle | 34 | a failure loses its evidence, or a run leaks a process or a descriptor |
| the console script | 9 | the passthrough changes an argument or an exit code |
| the download backends | 8 | the curl path or the stream fallback breaks |
| the published release, driven for real | 6 | the native release, doctor, or the live MCP surface changed |
| **total** | **865** | |

A browser-backed case is not skipped silently: set `FLASHBROWSE_TEST_BINARY` to a
real binary, and set `FLASHBROWSE_REQUIRE_TEST_DEPS=1` so a missing one fails the
run instead of skipping (that is what CI does). Two extra switches opt into the
network: `FLASHBROWSE_INTEGRATION_DOWNLOAD=1` installs the published release, and
`FLASHBROWSE_INTEGRATION_PAGE=1` loads one real page.

```bash
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse \
FLASHBROWSE_REQUIRE_TEST_DEPS=1 \
FLASHBROWSE_INTEGRATION_DOWNLOAD=1 \
FLASHBROWSE_INTEGRATION_PAGE=1 \
vendor/bin/phpunit
```

## Troubleshooting

**`BinaryException`.** No executable was found, the file is not executable, or
the one on `PATH` is an npm JavaScript shim. The message names which, and gives
both remedies: set `binaryPath` or `FLASHBROWSE_BIN`, or install the native
release.

**`VerificationException`.** The archive or the cached copy did not match the
pin. A cached copy that fails its digest is removed rather than run; a mirror
that rewrites bytes keeps failing, which is what the check is for.

**The archive is refused with "min_glibc".** The Linux asset links against a
newer glibc than the host has. The message names both versions. Use an older
native release or a newer host; the client will not run a binary the loader
cannot start.

**`DependencyException` on the cache.** Point `cacheDir` or
`FLASHBROWSE_PHP_CACHE` at a directory the process may write.

**A command has no output.** `FlashbrowseException` carries `output` as well as
`stderr`: `doctor`, `stats`, and `close` print their answer and then exit
non-zero, so the answer is on the exception, not in a return value.

**`McpTimeoutException`, or a handshake that never completes.** The three
timeouts in `McpClientOptions` (request, initialize, shutdown) are separate. A
server that refuses the pinned revision is asked again with the next revision in
the chain; a timeout or a framing failure is reported as itself and never
retried.

**A long-running PHP-FPM request pays for a process per request.** That is the
request-scoped model, not a defect: keep one client alive inside a worker (a
queue worker, `php -S`, Swoole, or Workerman) when the per-request cost matters,
or use the CLI methods, which are one process per call by design.

**`update` is refused.** `update` without `--check` throws: this package owns the
binary it installed, so a package upgrade is what moves you to a newer native
release.

**A session id is refused.** `act` and `close` need an id the native CLI accepts
(`[A-Za-z0-9_-]{1,64}`). An id outside that set is passed through untouched and
not managed.


## What this package does not do

- It does not hold a browser of its own. The native binary owns every browser.
- It does not implement `update` without `--check`: a binary this package
  installed is one it verified, so replacing it behind the verification is not
  offered. Raise the package version to move to a newer native release.
- It does not manage a session whose id the CLI would refuse, and it does not
  re-attach to a browser whose record names a remote endpoint.
- It does not run a server-facing MCP feature (roots, sampling): a server request
  for one is answered with `-32601` rather than left hanging.

## License

Apache-2.0, declared in `composer.json`. A Composer package has no field that
carries a license file, so the text is the repository's [LICENSE](../../LICENSE).
