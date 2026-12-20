# flashbrowse clients

Language clients for [flashbrowse](https://github.com/nhrbuilds/flashbrowse): a
browser controller that returns a token-compressed accessibility tree with
numbered action ids, and an MCP server that speaks JSON-RPC over stdio.

Each client lets a user of its language install a single package and drive the
native binary without writing an integration of their own: it finds an installed
executable, otherwise downloads the pinned native release for the platform,
verifies its length and SHA-256 against the published digests, keeps a verified
copy in the user cache, and exposes the CLI and the MCP server through typed
APIs.

Two clients live in this repository, Python and .NET. The others have their own:

| Language | Install | Repository |
| --- | --- | --- |
| JavaScript and TypeScript | `npm install @nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-js](https://github.com/nhrbuilds/flashbrowse-js) |
| Go | `go get github.com/nhrbuilds/flashbrowse-go` | [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) |
| Python | `pip install flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) (this repository) |
| .NET | `dotnet add package Flashbrowse` | [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) (this repository) |
| PHP | `composer require nhrbuilds/flashbrowse` | [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php) |

The [npm wrapper](https://github.com/nhrbuilds/flashbrowse-js) is the reference
implementation of the pattern. Every client is built to the same shape, and all
five implement the contract in [spec/conformance.json](spec/conformance.json).

| Language | Package | Cases | API reference |
| --- | --- | --- | --- |
| Python | `flashbrowse` (PyPI) | 893 | [clients/python/README.md](clients/python/README.md) |
| .NET | `Flashbrowse` (library) and `Flashbrowse.Tool` (command `flashbrowse-dotnet`) on NuGet | 494 | [clients/dotnet/README.md](clients/dotnet/README.md) |

1387 cases across the two suites, every one of them a live assertion that can
fail. The counts are the cases each suite runs with the require flags set, so no
case skips itself out. Each client's README lists what its own suite covers.

**Both are pre-release and unpublished.** The package names are reserved but
nothing has been pushed to PyPI or NuGet yet, so the install commands above
start working on the first release and not before. Each client is versioned
`1.13.0`, the same number as the native release it pins, and every package
points at native v1.13.0.

## Install and first call

Each client's README carries its full API, every option, its error types, its
binary resolution rules, and a troubleshooting section. These are the shortest
working examples.

### Python

```bash
pip install flashbrowse
```

```python
from flashbrowse import Flashbrowse

print(Flashbrowse().open("example.com"))
```

Python 3.10 or newer. The distribution is `flashbrowse` and the console
script is `flashbrowse-py`; the script keeps that name so it never collides with
the native binary. It forwards its arguments to the native CLI, so it can also
be used as an MCP server entry.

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

## The pin

`pins/native.json` names the native release every client drives: the tag, the
version, the commit, and for each of the five published platforms the archive
name, its length, the archive digest, the executable digest inside it, and the
glibc floor.

The two clients here carry a copy of that file, and `tools/sync_pins.py` writes
all of them from one source:

| Copy | Where |
| --- | --- |
| Python | `clients/python/src/flashbrowse/_pins/native.json` |
| .NET | `clients/dotnet/src/Flashbrowse/Pins/native.json` |

The standalone clients carry their own copy: `pins/native.json` at the root of
[nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) and of
[nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php), each
with the tool that writes and verifies it. This repository writes the copies it
owns; it does not reach into another repository, and every repository's CI
verifies its own.

`python3 tools/sync_pins.py --check` fails when a copy of a client present in
the checkout has drifted from `pins/native.json`, so the pin cannot
half-migrate. It checks the two copies here; a client that is not in a checkout
is skipped and named as skipped.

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
  client must show, written by people and implemented five times.

`tools/generate_spec.py --check` fails when the committed surface files disagree
with the binary, so a client cannot be built against a surface that no longer
exists. Each standalone client repository carries the same three JSON files and
the same generator, so it can regenerate and verify them without this
repository. [spec/README.md](spec/README.md) explains how a case is written.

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

## Release order

The native release comes first and the clients follow it: a client ships a pin,
so it cannot be released before the release that pin names exists. The short
version is that `tools/sync_pins.py --tag vX.Y.Z` re-pins the two copies here
from the published release, `tools/generate_spec.py` regenerates the surface
files from the new binary, and the client versions move after both are green.
Each standalone client repository re-pins and verifies itself, on its own tag,
after this repository is green. [docs/releasing.md](docs/releasing.md) has the
checklist, the tag names, and the gates.

## Layout

```
pins/native.json        the native release every client drives: tag, version, per-platform digests
spec/cli-flags.json     every CLI flag and its accepted values, generated from the binary's --help
spec/tool-surface.json  every MCP tool and its schema, generated from the binary's MCP server
spec/conformance.json   the behaviour every client must show, case by case
tools/sync_pins.py      writes pins/native.json from the release's own SHA256SUMS and manifest
tools/generate_spec.py  writes spec/*.json and spec/*.md from a binary
scripts/                the repository checks: dashes, links, the pinned download, package shape
clients/python          the Python package (flashbrowse)
clients/dotnet          the .NET package and its flashbrowse-dotnet tool
```

The Go client is [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go)
and the PHP client is [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php);
each carries its own copy of `spec/`, the pin, and the tools below.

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

# Compare the client copies against pins/native.json (offline, no network)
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

A client that lives here takes one edit and no new copies of anything: append
that client's pin path to `CLIENT_PIN_TARGETS` in `tools/sync_pins.py`, and read
the same `spec/` files.

```python
CLIENT_PIN_TARGETS = (
    REPO_ROOT / "clients" / "python" / "src" / "flashbrowse" / "_pins" / "native.json",
    REPO_ROOT / "clients" / "dotnet" / "src" / "Flashbrowse" / "Pins" / "native.json",
    REPO_ROOT / "clients" / "rust" / "pins" / "native.json",   # one line
)
```

`python3 tools/sync_pins.py --check` then fails until the new client's copy is
current, so the pin cannot half-migrate. From there a client implements
`spec/conformance.json`, which names the behaviour rather than the code, and
gets its flag list from `spec/cli-flags.json` and its tool list from
`spec/tool-surface.json` instead of transcribing either.

A client that ships as its own repository copies `spec/`, `pins/native.json`
and the three tools in `tools/`, and keeps them current on its own release. The
Go and PHP repositories are the worked examples.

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
