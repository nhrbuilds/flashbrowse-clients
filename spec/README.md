# The spec

Everything in this directory is a contract between the native release and every
flashbrowse client, whichever repository it ships from.

| File | Written by | Meaning |
| --- | --- | --- |
| `cli-flags.json` | `tools/generate_spec.py` | Every flag the binary accepts, with the values it accepts, its default, and its environment variable. |
| `cli-flags.md` | `tools/generate_spec.py` | The same, readable. |
| `tool-surface.json` | `tools/generate_spec.py` | Every MCP tool the server exposes, with the full input schema and the negotiated protocol revision. |
| `tool-surface.md` | `tools/generate_spec.py` | The same, readable. |
| `conformance.json` | a person | The behaviour every client must show, written so it can be implemented from the text alone. |
| `conformance.md` | `tools/generate_spec.py` | The same, readable. |

`pins/native.json` at the repository root is the other half of the contract: the
release whose surface these files describe, and the digests of every archive it
publishes.

## How a client uses this

1. **Its flags.** Load `cli-flags.json` and generate or verify the typed options.
   The Python client does not generate code; it keeps a small parity test that
   renders every option and asserts the flag set equals the spec's, so a native
   flag that has no option fails the build rather than being discovered by a user.
2. **Its tools.** `tool-surface.json` is what the MCP server answers, so a client
   can type its tool names from it, or compare at runtime. The Python client
   keeps it as the drift reference and checks it against a live server.
3. **Its behaviour.** Implement `conformance.json`. Every case is stated as an
   observable assertion, and the Python suite has exactly one test per case,
   with a test that fails when a case has none.

## Regenerating

```bash
FLASHBROWSE_BIN=/path/to/flashbrowse python tools/generate_spec.py
FLASHBROWSE_BIN=/path/to/flashbrowse python tools/generate_spec.py --check
```

The binary is asked for its own `--help` for each command and is asked, over
stdio, to `initialize` and `tools/list`. Nothing here is transcribed from a
document, so a release that adds a flag or a tool is visible the moment the
generator runs.

## Changing the contract

A conformance case is a promise to five clients, so it changes only when the
behaviour must: adding a case is normal, weakening one is a decision that
belongs in review. The Python implementation of a case lives in
`clients/python/tests/test_conformance.py` and is named after its id.
