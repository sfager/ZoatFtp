# ZoatFtp

.NET 10 client library for FTP, FTPS and SFTP behind one async API.

**Current phase: 1 (FTP control channel). Status: in progress (unit-tested part committed; integration tests against vsftpd and Pure-FTPd pending). Phase 0 accepted 2026-12-23.**
Update this line when Stephen accepts a phase.

## Where things are

- `docs/implementation-guide.md`: the full specification. It is long, so read the sections for the current phase, not the whole file every session.
- `docs/decisions.md`: log of decisions made during the build.
- `docs/conformance.md`: map of RFC section to class to test.

| Phase | Guide sections to read |
| --- | --- |
| 0 | Purpose, Scope, Solution and project layout, Public API design, Exceptions, Timeouts, SOCKS5 (options and dialer types), Testing strategy, Build plan |
| 1 | FTP implementation, SOCKS5 proxy support, Logging and telemetry, Security requirements |
| 2 | FTP implementation (data connections, resume, abort, listing), Performance and memory |
| 3 | FTPS implementation |
| 4 | SSH provider model, SSH.NET provider |
| 5 | Native provider, SSH transport, User authentication, Connection protocol |
| 6 | SFTP session, SFTP versions 4 to 6, Performance and memory |
| 7 | License and packaging, AOT and trimming, Clear Command Channel |

Read "Security requirements" and "Decisions" in every phase.

## Working rules

1. Work on the current phase only. Stop when its acceptance criteria pass, show the results, and wait for Stephen's approval before starting the next.
2. The RFC wins over the guide for wire behavior. Log any conflict in `docs/decisions.md`.
3. Cite the governing RFC section in an XML doc comment on every class that implements wire behavior.
4. Never weaken a security default to make a test pass. Supply trusted test certificates and known host keys instead.
5. Ask before adding a NuGet dependency that the guide does not list, and before switching to an alternative in the Decisions table.
6. If an acceptance criterion cannot be checked on this machine, say so. Do not report it as passed.
7. Do not start the Azure DevOps Pipelines work until v1 is complete.

## Code rules

- `net10.0`, C# 14, nullable enabled, warnings as errors.
- Async only, with a `CancellationToken` on every I/O method. No `.Result` or `.Wait()`. `Task.Run` is allowed only in `ZoatFtp.Ssh.SshNet`.
- `ConfigureAwait(false)` on every await in `src/`.
- Trim-safe and Native AOT-safe: no reflection, `dynamic` or runtime code generation.
- Remote paths go through `RemotePath`, never `System.IO.Path`.
- All outbound TCP goes through `IConnectionDialer`, except in `ZoatFtp.Ssh.SshNet`, where SSH.NET opens its own sockets.
- Bounds-check every length read from the network before allocating.
- Never log passwords, keys, passphrases or proxy credentials.
- Package versions live in `Directory.Packages.props`.
- Public API changes must be recorded in `PublicAPI.Unshipped.txt`.

## Tests

- NUnit with Arrange / Act / Assert, named `Method_Scenario_ExpectedResult`, one behavior per test.
- Categories: `Unit` (no network), `Integration` (needs Docker), `Interop` (nightly matrix).
- No sleeps. Use `TimeProvider` and `FakeTimeProvider`.
- When a required RFC section is implemented, add its row to `docs/conformance.md` in the same change.

## Commands

These work once Phase 0 has created the solution.

```bash
dotnet build -warnaserror
dotnet test --filter Category=Unit
dotnet test --filter Category=Integration   # Docker must be running
```
