# Security policy

## Supported versions

The clients in this repository are pre-release and unpublished. Security fixes
land on `main` and are listed in [CHANGELOG.md](CHANGELOG.md); there is no
maintained older branch to backport to yet.

## Report a vulnerability

Report suspected vulnerabilities privately through GitHub's private reporting
form on this repository: open the **Security** tab and choose **Report a
vulnerability**. If that form is not available to you, contact the maintainer at
https://github.com/nhrbuilds and say that you have a security report, without
the details in a public place.

Please do not open a public issue, a public pull request, or a discussion for a
suspected vulnerability.

Include what you can of the following:

- the client and version, and the native version from `pins/native.json`;
- the operating system and its version;
- the smallest call or script that shows the problem;
- what an attacker gains, and what they need to be able to do first;
- whether the same problem reproduces against the pinned release.

## What to expect

- An acknowledgement within seven days.
- An assessment, with a severity and a proposed fix or a reason it is not a
  vulnerability, within thirty days.
- Credit in the changelog and the release notes, unless you ask to stay
  anonymous.

## Scope

The clients resolve, verify, download, and run a native executable, and speak
MCP over its standard streams. Reports in these areas are in scope:

- accepting an archive, an executable, or a response that does not match the
  pin, or that was served by a party that cannot be trusted;
- writing outside the documented cache directory, or leaving a downloaded file
  executable before it has been verified;
- injecting an argument into the native command line, or letting a value in a
  typed option become a separate argument;
- a leak of a secret in logs, error messages, or metrics;
- in the MCP client, accepting a message that a peer could use to grow memory
  without bound, to confuse request and response ids, or to make the client act
  on a server it did not start.

Reports about the native binary itself belong in
https://github.com/nhrbuilds/flashbrowse. Reports about a package registry,
about GitHub itself, or about a browser the native binary drives are out of
scope here.
