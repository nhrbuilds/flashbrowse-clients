# Contributing to flashbrowse-clients

Thank you for taking the time to help. This repository holds two clients for
the native [flashbrowse](https://github.com/nhrbuilds/flashbrowse) browser
controller: Python and .NET. The Go and PHP clients live in
[nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) and
[nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php), and
the npm wrapper in [nhrbuilds/flashbrowse-js](https://github.com/nhrbuilds/flashbrowse-js).
They are separate packages with one shared contract, and a change to that
contract has to land in all five.

Read [spec/README.md](spec/README.md) before changing anything that a client
implements, and [docs/releasing.md](docs/releasing.md) before touching a pin.

## House rules

1. **No em dash or en dash.** Not in code, comments, doc comments, user-facing
   strings, test names, commit messages, or documentation. Rewrite the sentence
   with a comma, a colon, a full stop, parentheses, or a plain hyphen. A range
   is written `2-4`. The check is `node scripts/check-dashes.mjs`, and CI fails
   on it.
2. **One contract, five implementations.** A behavior that is right for one
   client and wrong for another is a bug in one of them. If a contract case is
   ambiguous, fix the wording in `spec/` first, then the clients.
3. **The spec is generated, the conformance list is written.** Never edit
   `spec/cli-flags.json` or `spec/tool-surface.json` by hand: they come from a
   binary, through `tools/generate_spec.py`. `spec/conformance.json` is written
   by people and is the one place a requirement is stated.
4. **Each repository writes the pin copies it owns.** `pins/native.json` is
   the source here, and each client in this repository carries an identical
   copy. `python tools/sync_pins.py --check` fails when they drift. The
   standalone Go and PHP repositories have the same tool over their own copy,
   and nothing here reaches into them.
5. **Do not change client behavior in a documentation or metadata change.**
   Keep the two apart so a reviewer can read each on its own.

## Toolchains

| Client | Toolchain | Floor | Verified on |
| --- | --- | --- | --- |
| Python | CPython, `pip` | 3.10 | 3.10, 3.12, and 3.13 |
| .NET | .NET SDK 8.0 | 8.0.100 (`global.json`) | 8.0.100 and 8.0.428 |

The Go client's toolchains (Go 1.25.0, 1.25.9, and 1.27.2) and the PHP client's
(PHP 8.2 and 8.3) are documented and verified in their own repositories.

Node.js is needed for the dash check and Python 3 for the link check, the spec,
and the pin tools. None of them is needed to use a client.

## Get the native binary the suites run against

The cases that are marked `integration` run the real native executable. The
pinned release is what they must use, so download the asset the pin names and
check it before running anything:

```bash
python3 scripts/fetch_native.py            # writes .native/<version>/flashbrowse
export FLASHBROWSE_TEST_BINARY="$PWD/.native/1.14.1/flashbrowse"
```

`scripts/fetch_native.py` reads `pins/native.json`, downloads the archive for
the host platform, checks its length and SHA-256 against the pin, extracts the
executable, and checks that digest too. It refuses a pin it cannot verify.

Every suite turns a missing binary, a missing browser, or a skipped case into a
failure when `FLASHBROWSE_REQUIRE_TEST_DEPS=1` is set, which is what CI sets.
Run the suites that way; a skip is not a green result.

## Run the suites and the lints

### Python

```bash
cd clients/python
python3 -m venv .venv
.venv/bin/pip install -e ".[dev,style]"
.venv/bin/ruff check src tests
.venv/bin/mypy --strict src/flashbrowse
FLASHBROWSE_REQUIRE_TEST_DEPS=1 FLASHBROWSE_TEST_BINARY=... .venv/bin/pytest
```

### .NET

```bash
cd clients/dotnet
dotnet build -c Release
FLASHBROWSE_REQUIRE_TEST_DEPS=1 FLASHBROWSE_TEST_BINARY=... \
FLASHBROWSE_INTEGRATION_DOWNLOAD=1 dotnet test
dotnet pack -c Release -o nupkgs
```

The build treats warnings as errors, and a public member without XML
documentation is a warning.

### Repository checks

```bash
node scripts/check-dashes.mjs
python3 scripts/check-links.py
python3 tools/sync_pins.py --check
FLASHBROWSE_BIN="$FLASHBROWSE_TEST_BINARY" python3 tools/generate_spec.py --check
```

## Change a client

1. State the requirement in `spec/conformance.json` if it is new, with the same
   id in `spec/conformance.md`.
2. Implement it in the client, in the client's own idiom. An idiomatic Python
   client raises, and a .NET client takes a `CancellationToken`. The Go and PHP
   clients implement the same case in their own repositories.
3. Add a case that fails without the change. A test that passes against the old
   code proves nothing.
4. Run the suite with the require flag and the pinned binary, and report the
   count.

Do not weaken an existing test to make a change pass, and do not add a case that
asserts what the implementation happens to do rather than what the contract
says.

## Pull requests

- One logical change per pull request. Split a behavior fix from a metadata or
  documentation pass.
- Write the commit message in the imperative mood, name the client, and keep it
  under 72 characters. No em dashes.
- In the description, list the commands you ran, the case counts you saw, and
  which clients you did not touch and why.
- A change that touches the shared contract needs both suites here green,
  and the Go and PHP repositories need the same case in the same release.
- Do not bump `pins/native.json`, the client versions, or `CHANGELOG.md` in a
  change that is not a release. A release follows
  [docs/releasing.md](docs/releasing.md).
- Never commit a build artifact, a `.venv`, a build `bin/` or `obj/`
  directory, a downloaded binary, or anything from `.native/`.

## Report a bug

Open an issue with the client, its version, the native version from
`pins/native.json`, the operating system, the exact call, and what you expected
against what happened. A reproduction against the pinned release is worth more
than a description.

Report a security problem privately, as [SECURITY.md](SECURITY.md) describes,
not in a public issue.
