# flashbrowse-dotnet

The flashbrowse command, installed as a .NET tool. It finds the native
executable, verifies it against the pinned release, installs it when it is
missing, and forwards every argument to it unchanged.

```bash
dotnet tool install --global Flashbrowse.Tool
flashbrowse-dotnet --version
flashbrowse-dotnet open example.com
flashbrowse-dotnet mcp
```

The binary comes from `FLASHBROWSE_BIN`, then the verified copy in the cache,
then `flashbrowse` on `PATH`, then the pinned release for this platform, which
it downloads and verifies. The cache is `FLASHBROWSE_DOTNET_CACHE`, then
`<local application data>/flashbrowse-dotnet`.

`update` without `--check` is refused, because the tool owns the binary it
installed: `flashbrowse-dotnet update --check` reports the release channel, and
`dotnet tool update --global Flashbrowse.Tool` moves you to a newer native
release.

Exit codes, the standard output, and the standard error of the native command
are what the tool returns: it adds no output of its own. See
[clients/dotnet/README.md](../../README.md) for the library.
