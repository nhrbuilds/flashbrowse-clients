# Releasing

A client release follows a native release, never the other way around. Every
client drives a published native binary, verifies it against a pin, and ships
that pin inside its package, so a client cannot be released before the release
it points at exists.

There are three artifacts to keep in step: the pin, the generated surfaces, and
the client versions.

Three repositories now hold a pin, and each one writes and verifies what it
owns:

| Repository | Clients | Pin | Who writes it |
| --- | --- | --- | --- |
| [nhrbuilds/flashbrowse-clients](https://github.com/nhrbuilds/flashbrowse-clients) | Python, .NET | `pins/native.json` plus one copy per client | `tools/sync_pins.py` here |
| [nhrbuilds/flashbrowse-go](https://github.com/nhrbuilds/flashbrowse-go) | Go | `pins/native.json` plus `internal/pins/native.json` | its own `tools/sync_pins.py` |
| [nhrbuilds/flashbrowse-php](https://github.com/nhrbuilds/flashbrowse-php) | PHP | `pins/native.json` plus `src/Resources/native.json` | its own `tools/sync_pins.py` |

No repository reaches into another. This one writes the copies it owns and
verifies them; each standalone repository runs the same tool over its own two
files, on its own tag. The npm wrapper repins itself the same way.

## 1. Native release first

The native repository publishes a tagged release with one archive per platform,
a `SHA256SUMS` file, and a `release-manifest.json`. Nothing in any client
repository is written by hand from that release: `tools/sync_pins.py` reads the
release, downloads every archive, checks each one against the published digest,
hashes the executable inside, and only then writes the pin. A release that is not
fully published cannot be pinned.

## 2. Re-pin the clients

In this repository:

```bash
python3 tools/sync_pins.py --tag vX.Y.Z
python3 tools/sync_pins.py --check
```

The first command writes `pins/native.json` and the client copies here from one
source, and it is the **only** step that verifies a release: no CI job performs
it, because it needs the network and the release assets. The second command is
offline and fails when a copy has drifted from `pins/native.json`, which is what
CI runs; it says nothing about whether the pin still matches the published
release. A bare `sync_pins.py`, with no `--tag`, re-runs the verification for the
tag already pinned.

The two copies here are:

| Client | Copy |
| --- | --- |
| Python | `clients/python/src/flashbrowse/_pins/native.json` |
| .NET | `clients/dotnet/src/Flashbrowse/Pins/native.json` |

They must stay byte for byte identical. A client reads its own copy at run time,
so a half-migrated pin is a release that behaves differently depending on which
language called it. `sync_pins.py --check` names the copy that is stale.

The standalone clients are re-pinned the same way, in their own repositories and
after this one is green:

```bash
# in nhrbuilds/flashbrowse-go and in nhrbuilds/flashbrowse-php
python3 tools/sync_pins.py --tag vX.Y.Z
python3 tools/sync_pins.py --check
```

Their pins must move to the same tag, because all five clients are versioned with
the native release and a user of one language must not get a different native
version from a user of another.

## 3. Regenerate the surfaces

`spec/cli-flags.json` and `spec/tool-surface.json` are generated from a running
binary, never edited by hand:

```bash
python3 scripts/fetch_native.py
FLASHBROWSE_BIN="$PWD/.native/1.14.1/flashbrowse" python3 tools/generate_spec.py
FLASHBROWSE_BIN="$PWD/.native/1.14.1/flashbrowse" python3 tools/generate_spec.py --check
```

The `--check` run fails when the committed files and the binary disagree, so a
native release that adds a flag or a tool cannot ship behind a stale surface.
`spec/conformance.json` is written by people: read the native changelog, decide
whether the contract gained or lost a case, and update both the JSON and its
Markdown page.

Each standalone repository carries its own copy of `spec/` and the same
`tools/generate_spec.py`, and regenerates and verifies it there. The three copies
of the contract are kept in step by this checklist, not by a script that reaches
across repositories.

## 4. Move the client versions

Every client carries the native release's version, so a native re-pin moves all
of them to that number at once. There is one version across the native release,
the Rust crates, the npm wrapper and these clients; a client version never means
something else.

| Client | Where the version lives | Tag |
| --- | --- | --- |
| Python | `version` in `clients/python/pyproject.toml`, and `__version__` in `src/flashbrowse/_version.py` | `clients/python/v1.14.1` |
| .NET | `Version` in both `.csproj` files; `Directory.Build.targets` states the assembly identity from it, and that identity is what the MCP client reports | `clients/dotnet/v1.14.1` |
| Go | the module tag itself, at the root of `nhrbuilds/flashbrowse-go`; the version the client reports in `initialize` is `defaultClientVersion` in `options.go` | `v1.14.1` |
| PHP | the tag, at the root of `nhrbuilds/flashbrowse-php`, plus `McpClient::DEFAULT_CLIENT_VERSION` for the version the client reports | `v1.14.1` |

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

Then run the two suites with the require flags and the pinned binary, as
[CONTRIBUTING.md](../CONTRIBUTING.md) describes, and confirm that no case was
skipped. A skipped case is not a passing case: it is a case that did not run.

Each standalone repository runs its own gate, which is the same list plus its
own suite, and its CI job is the record. Push the native client repositories in
the order the release needs them, and do not tag one before its pin names a
release that exists.

The publish order is the order in which a reader can try the clients: Python,
Go, .NET, PHP, and the npm wrapper. Each publication is independent, and a
failure in one does not hold the others back, because every package carries its
own copy of the pin.

## What must never happen

- A pin that names a tag which does not exist, or a commit that was never
  tagged. `sync_pins.py` refuses to write a pin it could not verify.
- A client copy of the pin that differs from the `pins/native.json` beside it.
  That is the check in each repository, over the copies that repository owns.
- A surface file edited by hand, or a `--check` gate waived because the change
  "is obviously fine".
- A client released before the native release it pins.
- A client released at a different native version from the other clients.
