# flashbrowse-clients

Language clients for [flashbrowse](https://github.com/nhrbuilds/flashbrowse): a
browser controller that returns a token-compressed accessibility tree with
numbered action ids, and an MCP server that speaks JSON-RPC over stdio.

Four clients live in this one repository. Each lets a user of its language
install a single package and drive the native binary without writing an
integration of their own: it finds an installed executable, otherwise downloads
the pinned native release for the platform, verifies its length and SHA-256
against the published digests, keeps a verified copy in the user cache, and
exposes the CLI and the MCP server through typed APIs.

The [npm wrapper](https://github.com/nhrbuilds/flashbrowse-js) is the reference
implementation of the pattern. Every client here is built to the same shape.

| Language | Package | Cases | API reference |
| --- | --- | --- | --- |
| Python | `flashbrowse-py` (PyPI) | 893 | [clients/python/README.md](clients/python/README.md) |
| Go | module `github.com/nhrbuilds/flashbrowse-clients/clients/go`, package `flashbrowse` | 828 | [clients/go/README.md](clients/go/README.md) |
| .NET | `Flashbrowse` (library) and `Flashbrowse.Tool` (command `flashbrowse-dotnet`) on NuGet | 494 | [clients/dotnet/README.md](clients/dotnet/README.md) |
| PHP | `nhrbuilds/flashbrowse-client` (Packagist) | 865 | [clients/php/README.md](clients/php/README.md) |

3079 cases across the four suites, every one of them a live assertion that can
fail. The counts above are the cases each suite runs with the require flags set,
so no case skips itself out. [spec/conformance.json](spec/conformance.json)
holds the 41 behaviours that all four implement, and each client's README lists
what else its own suite covers.

**All four are pre-release and unpublished.** The package names are reserved but
nothing has been pushed to PyPI, the Go module proxy, NuGet, or Packagist yet, so
the install commands below start working on the first release and not before.
Each client is versioned `1.13.0`, the same number as the native release it
pins, and every package points at native v1.13.0.

## Install and first call

Each client's README carries its full API, every option, its error types, its
binary resolution rules, and a troubleshooting section. These are the shortest
working examples.

### Python

```bash
pip install flashbrowse-py
```

```python
from flashbrowse import Flashbrowse

print(Flashbrowse().open("example.com"))
```

Python 3.10 or newer. The `flashbrowse-py` console script forwards its arguments
to the native CLI, so it can also be used as an MCP server entry.

### Go

```bash
go get github.com/nhrbuilds/flashbrowse-clients/clients/go
go install github.com/nhrbuilds/flashbrowse-clients/clients/go/cmd/flashbrowse-go@latest
```

```go
client := flashbrowse.NewClient(nil)
tree, err := client.Open(context.Background(), "example.com", nil)
if err != nil {
    log.Fatal(err)
}
fmt.Print(tree)
```

Go 1.25 or newer. The MCP client is built on the official Go MCP SDK.

### .NET

```bash
dotnet add package Flashbrowse
dotnet tool install -g Flashbrowse.Tool
```

```csharp
using Flashbrowse;

using FlashbrowseClient client = new();
Console.WriteLine(await client.OpenAsync("example.com"));
```

`net8.0`. The MCP client is built on the official C# SDK, and
`flashbrowse-dotnet` forwards its arguments to the native CLI.

### PHP

```bash
composer require nhrbuilds/flashbrowse-client
```

```php
use Nhrbuilds\Flashbrowse\Flashbrowse;

echo (new Flashbrowse())->open('example.com');
```

PHP 8.2 or newer. PHP has no official MCP SDK, so the MCP client here is the
protocol written out over newline-delimited JSON on the server's standard
streams.

## The shared pin

`pins/native.json` names the native release every client drives: the tag, the
version, the commit, and for each of the five published platforms the archive
name, its length, the archive digest, the executable digest inside it, and the
glibc floor. Each client carries a copy of that file, and
`tools/sync_pins.py` writes all of them from one source:

| Copy | Where |
| --- | --- |
| Python | `clients/python/src/flashbrowse/_pins/native.json` |
| Go | `clients/go/internal/pins/native.json` |
| .NET | `clients/dotnet/src/Flashbrowse/Pins/native.json` |
| PHP | `clients/php/src/Resources/native.json` |

`python3 tools/sync_pins.py --check` fails when any copy of a client present in
the checkout has drifted from `pins/native.json`, so the pin cannot half-migrate.
It checks four copies here; a client that is not in a checkout is skipped and
named as skipped, so a tree that holds one client can still run the gate.

The pin is also the only source of a download URL, a length, and a digest, so a
client never trusts a mirror or a redirect for what it runs: it hashes the
archive while it streams, hashes the executable after extracting it, and hashes
the cached copy again before every run.

## The shared contract

`spec/` holds the behaviour, not an implementation of it:

- `spec/cli-flags.json` and `spec/cli-flags.md`: every CLI flag, its accepted
  values, and the command it belongs to, generated from the binary's own help.
- `spec/tool-surface.json` and `spec/tool-surface.md`: every MCP tool, its
  description, and its schema, generated from the binary's own MCP server.
- `spec/conformance.json` and `spec/conformance.md`: the 41 behaviours every
  client must show, written by people and implemented four times.

`tools/generate_spec.py --check` fails when the committed surface files disagree
with the binary, so a client cannot be built against a surface that no longer
exists. [spec/README.md](spec/README.md) explains how a case is written.

## Running a suite

Every suite runs offline except the cases that need the real binary or the
network. Those cases skip when their dependency is missing, and
`FLASHBROWSE_REQUIRE_TEST_DEPS=1` turns the skip into a failure, which is what CI
and every release check sets. The numbers below are what each command reports
with the published v1.13.0 binary in `FLASHBROWSE_TEST_BINARY`.

`python3 scripts/fetch_native.py` downloads the pinned release for the host,
verifies it against the pin, and prints the path to put in that variable.

### Python, 893 cases, Python 3.10 or newer

```bash
cd clients/python
python3 -m venv .venv && . .venv/bin/activate
pip install -e ".[dev,style]"
ruff check src tests
mypy --strict src/flashbrowse
FLASHBROWSE_REQUIRE_TEST_DEPS=1 \
  FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse pytest
```

Measured on Python 3.10, 3.12, and 3.13: 893 passed, 0 skipped, 0 failed on
each. Python 3.10 is the lowest version the official `mcp` SDK installs on.

### Go, 828 cases, Go 1.25 or newer

```bash
cd clients/go
gofmt -l .
go vet ./...
staticcheck ./...
FLASHBROWSE_REQUIRE_TEST_DEPS=1 \
  FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse go test ./...
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse go test -race ./...
```

Measured on Go 1.25.0, the version `go.mod` declares, on Go 1.25.9, the newest
1.25 patch, and on Go 1.27.2: 828 passed, 0 skipped, 0 failed on all three, and
the same under `-race` on 1.27.2.
The count includes two runnable godoc examples, which run as cases. `go.mod`
declares `go 1.25.0`. The MCP client is built on the official Go SDK, the
offline cases run the test binary itself as both the fake CLI and the fake
server, and `goleak` fails the suite on a leaked goroutine.

### .NET, 494 cases, .NET 8

```bash
cd clients/dotnet
dotnet build -c Release
FLASHBROWSE_REQUIRE_TEST_DEPS=1 \
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse \
FLASHBROWSE_INTEGRATION_DOWNLOAD=1 \
  dotnet test
dotnet pack -c Release -o nupkgs   # Flashbrowse and Flashbrowse.Tool
```

`global.json` declares SDK `8.0.100` with `rollForward: latestFeature`, so any
8.0 SDK builds it. Measured on SDK 8.0.100 and on 8.0.428: 494 passed, 0
skipped, 0 failed on both. The
MCP client is built on the official C# SDK, and the suite spawns a .NET fixture
as its fake executable, so the offline cases need no browser, no native binary,
and no network.

### PHP, 865 cases, PHP 8.2 or newer

```bash
cd clients/php
composer install
vendor/bin/php-cs-fixer fix --dry-run --diff
FLASHBROWSE_REQUIRE_TEST_DEPS=1 \
FLASHBROWSE_TEST_BINARY=/path/to/flashbrowse \
FLASHBROWSE_INTEGRATION_DOWNLOAD=1 \
FLASHBROWSE_INTEGRATION_PAGE=1 \
  vendor/bin/phpunit
```

Measured on PHP 8.2.36 and on PHP 8.3.6: 865 cases, 2955 assertions, 0 skipped,
0 failed on both. `composer.json` declares `php >=8.2`. The last two switches
are opt in: one installs and verifies the published release, the other loads one
real page through the MCP client, and both need the network (the second also
needs a browser).

## Release order

The native release comes first and the clients follow it: a client ships a pin,
so it cannot be released before the release that pin names exists. The short
version is that `tools/sync_pins.py --tag vX.Y.Z` re-pins all four copies from
the published release, `tools/generate_spec.py` regenerates the surface files
from the new binary, and the client versions move after both are green.
[docs/releasing.md](docs/releasing.md) has the checklist, the tag names, and the
gates.

## Layout

```
pins/native.json        the native release every client drives: tag, version, per-platform digests
spec/cli-flags.json     every CLI flag and its accepted values, generated from the binary's --help
spec/tool-surface.json  every MCP tool and its schema, generated from the binary's MCP server
spec/conformance.json   the behaviour every client must show, case by case
tools/sync_pins.py      writes pins/native.json from the release's own SHA256SUMS and manifest
tools/generate_spec.py  writes spec/*.json and spec/*.md from a binary
scripts/                the repository checks: dashes, links, the pinned download, package shape
clients/python          the Python package (flashbrowse-py)
clients/go              the Go package and its cmd/flashbrowse-go
clients/dotnet          the .NET package and its flashbrowse-dotnet tool
clients/php             the Composer package (nhrbuilds/flashbrowse-client)
```

## Two files are generated, two are written

`spec/cli-flags.json` and `spec/tool-surface.json` are produced by
`tools/generate_spec.py` from a running binary, never copied by hand, and
`--check` fails when either drifts from the binary. `spec/conformance.json` and
`pins/native.json` are written by people or by the release itself:
`tools/sync_pins.py` downloads every archive the release publishes, checks it
against the release's `SHA256SUMS` and `release-manifest.json`, hashes the
executable inside, and writes the pin.

```bash
# Re-pin after a native release (needs the network)
python3 tools/sync_pins.py --tag vX.Y.Z

# Compare the four client copies against pins/native.json (offline, no network)
python3 tools/sync_pins.py --check

# Regenerate the surface files from a binary
FLASHBROWSE_BIN=/path/to/flashbrowse python3 tools/generate_spec.py

# Fail when the binary and the committed files disagree
FLASHBROWSE_BIN=/path/to/flashbrowse python3 tools/generate_spec.py --check
```

`generate_spec.py` takes the binary from `--binary` or `FLASHBROWSE_BIN`, and any
copy of the pinned binary satisfies it, whatever it is named and wherever it
sits: the generator normalises the program name out of clap's own help text, so
the committed spec never records the path it was produced from.

## Adding the next client

Adding a client takes one edit and no new copies of anything: append that
client's pin path to `CLIENT_PIN_TARGETS` in `tools/sync_pins.py`, and read the
same `spec/` files.

```python
CLIENT_PIN_TARGETS = (
    REPO_ROOT / "clients" / "python" / "src" / "flashbrowse" / "_pins" / "native.json",
    REPO_ROOT / "clients" / "go" / "internal" / "pins" / "native.json",
    REPO_ROOT / "clients" / "dotnet" / "src" / "Flashbrowse" / "Pins" / "native.json",
    REPO_ROOT / "clients" / "php" / "src" / "Resources" / "native.json",
    REPO_ROOT / "clients" / "rust" / "pins" / "native.json",   # one line
)
```

`python3 tools/sync_pins.py --check` then fails until the new client's copy is
current, so the pin cannot half-migrate. From there a client implements
`spec/conformance.json`, which names the behaviour rather than the code, and
gets its flag list from `spec/cli-flags.json` and its tool list from
`spec/tool-surface.json` instead of transcribing either.

## Testing without a browser

The conformance suite needs no browser and no network: fake executables,
fake archives served over loopback, and a fake MCP server cover the resolution,
process, session, and protocol behaviour. The cases that need the real binary
are marked `integration` and run when `FLASHBROWSE_TEST_BINARY` names one.
Browser, soak, and stress runs belong to the machines that run them, not to this
repository's test suite.

## Community

- [CONTRIBUTING.md](CONTRIBUTING.md): how to build, test, and send a change.
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md): the Contributor Covenant, and how to
  report an incident.
- [SECURITY.md](SECURITY.md): how to report a vulnerability privately, and what
  is in scope.
- [CHANGELOG.md](CHANGELOG.md): what changed, per release.
- [LICENSE](LICENSE): Apache-2.0.
