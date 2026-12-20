# Releasing

A client release follows a native release, never the other way around. Every
client here drives a published native binary, verifies it against a pin, and
ships that pin inside its package, so a client cannot be released before the
release it points at exists.

There are three artifacts to keep in step: the pin, the generated surfaces, and
the client versions.

## 1. Native release first

The native repository publishes a tagged release with one archive per platform,
a `SHA256SUMS` file, and a `release-manifest.json`. Nothing in this repository
is written by hand from that release: `tools/sync_pins.py` reads the release,
downloads every archive, checks each one against the published digest, hashes
the executable inside, and only then writes the pin. A release that is not
fully published cannot be pinned.

## 2. Re-pin the clients

```bash
python3 tools/sync_pins.py --tag vX.Y.Z
python3 tools/sync_pins.py --check
```

The first command writes `pins/native.json` and all four client copies from one
source, and it is the **only** step that verifies a release: no CI job performs
it, because it needs the network and the release assets. The second command is
offline and fails when any copy has drifted from `pins/native.json`, which is
what CI runs; it says nothing about whether the pin still matches the published
release. A bare `sync_pins.py`, with no `--tag`, re-runs the verification for
the tag already pinned.

The four copies are:

| Client | Copy |
| --- | --- |
| Python | `clients/python/src/flashbrowse/_pins/native.json` |
| Go | `clients/go/internal/pins/native.json` |
| .NET | `clients/dotnet/src/Flashbrowse/Pins/native.json` |
| PHP | `clients/php/src/Resources/native.json` |

They must stay byte for byte identical. A client reads its own copy at run time,
so a half-migrated pin is a release that behaves differently depending on which
language called it. `sync_pins.py --check` names the copy that is stale.

## 3. Regenerate the surfaces

`spec/cli-flags.json` and `spec/tool-surface.json` are generated from a running
binary, never edited by hand:

```bash
python3 scripts/fetch_native.py
FLASHBROWSE_BIN="$PWD/.native/1.12.3/flashbrowse" python3 tools/generate_spec.py
FLASHBROWSE_BIN="$PWD/.native/1.12.3/flashbrowse" python3 tools/generate_spec.py --check
```

The `--check` run fails when the committed files and the binary disagree, so a
native release that adds a flag or a tool cannot ship behind a stale surface.
`spec/conformance.json` is written by people: read the native changelog, decide
whether the contract gained or lost a case, and update both the JSON and its
Markdown page.

## 4. Move the client versions

Every client carries the native release's version, so a native re-pin moves all
four to that number at once. There is one version across the native release, the
Rust crates, the npm wrapper and these four clients; a client version never
means something else.

| Client | Where the version lives | Tag |
| --- | --- | --- |
| Python | `version` in `clients/python/pyproject.toml`, and `__version__` in `src/flashbrowse/_version.py` | `clients/python/v1.13.0` |
| Go | the module tag itself; the version the client reports in `initialize` is `defaultClientVersion` in `clients/go/options.go` | `clients/go/v1.13.0` |
| .NET | `Version` in both `.csproj` files; the assembly version is what the MCP client reports | `clients/dotnet/v1.13.0` |
| PHP | the tag, plus `McpClient::DEFAULT_CLIENT_VERSION` for the version the client reports | `clients/php/v1.13.0` |

Composer derives a package's version from its tag and `composer validate
--strict` refuses a `version` field, so the PHP package does not carry one. The
version it reports to a server comes from `McpClient::DEFAULT_CLIENT_VERSION`.

Record the release in [CHANGELOG.md](../CHANGELOG.md), naming the native version
the pin moved to and anything real that changed in the clients.

## 5. Verify, then publish

Run the whole gate from the repository root before tagging anything:

```bash
node scripts/check-dashes.mjs
python3 scripts/check-links.py
python3 tools/sync_pins.py --check
FLASHBROWSE_BIN=... python3 tools/generate_spec.py --check
```

Then run the four suites with the require flags and the pinned binary, as
[CONTRIBUTING.md](../CONTRIBUTING.md) describes, and confirm that no case was
skipped. A skipped case is not a passing case: it is a case that did not run.

The publish order is the order in which a reader can try the clients: Python,
Go, .NET, PHP. Each publication is independent, and a failure in one does not
hold the others back, because every package carries its own copy of the pin.

## What must never happen

- A pin that names a tag which does not exist, or a commit that was never
  tagged. `sync_pins.py` refuses to write a pin it could not verify.
- A client copy of the pin that differs from `pins/native.json`.
- A surface file edited by hand, or a `--check` gate waived because the change
  "is obviously fine".
- A client released before the native release it pins.
