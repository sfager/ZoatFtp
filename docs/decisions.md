# Decision log

Decisions made while building ZoatFtp, newest first. Decisions settled before the build started are in the "Decisions" section of [implementation-guide.md](implementation-guide.md) and are not repeated here.

Add an entry when:

- an RFC and the guide disagree
- a platform behaves differently than the guide expects (for example, TLS session reuse in Phase 3)
- Stephen approves a new dependency or a change to a settled decision

## Template

```markdown
## NNNN: Short title

- **Date:** YYYY-MM-DD
- **Phase:** N
- **Status:** Proposed | Accepted | Superseded by NNNN

**Context:** what came up, with the RFC section or test that showed it.

**Decision:** what we are doing.

**Consequences:** what this changes, including any guide section that is now out of date.
```

## Entries


## 0004: Protocol-specific exceptions live in Abstractions

- **Date:** 2026-12-22
- **Phase:** 0
- **Status:** Accepted

**Context:** The guide's package table puts "exception hierarchy" in `ZoatFtp.Abstractions`, but `FtpCommandException`, `SftpStatusException` and `SshDisconnectedException` name protocol details.

**Decision:** All exceptions in the guide's table, plus `ProxyConnectionException` and `ValidationException`, are in `ZoatFtp.Abstractions` (namespace `ZoatFtp`). Callers handle every protocol's failures through one package, and moving public types later would break `PublicAPI.Shipped.txt`.

**Consequences:** `ValidationException` derives from `ArgumentException` with `ParamName` set to the property name. It is not a `FileTransferException`, because options are checked before any connection exists.

## 0003: Options base class shape and `FileTransferClient.Create` deferred

- **Date:** 2026-12-22
- **Phase:** 0
- **Status:** Accepted

**Context:** The guide names an "options base" but does not define it, and `FileTransferClient.Create(Uri, ICredentials, ...)` needs the Ftp and Sftp packages, which Abstractions does not reference. Credentials (S12: string or `Func<ValueTask<string>>`) are also undefined for the shared base.

**Decision:** `FileTransferClientOptions` holds `Host`, `Port`, the six timeouts, `Proxy` and `TimeProvider`, and exposes `Validate()`. Credentials are left to the protocol options in Phases 1 and 4. `FileTransferClient.Create` is not part of Phase 0; it moves to the DI package or Phase 7.
`ChecksumAlgorithm` (Crc32, Md5, Sha1, Sha256, Sha512) and `TransferProgress(BytesTransferred, TotalBytes)` are minimal because the guide does not define them.

**Consequences:** Phase 1 adds credentials to `FtpClientOptions`. The Phase 0 public API has no `Create` factory.

## 0002: Test project layout and test-only dependency

- **Date:** 2026-12-22
- **Phase:** 0
- **Status:** Accepted

**Context:** The guide's layout has no project for Abstractions or TestKit tests, and `FakeTimeProvider` needs a package the guide does not list.

**Decision:** Stephen approved adding `tests/ZoatFtp.Abstractions.Tests` (also hosts the TestKit tests) and `Microsoft.Extensions.TimeProvider.Testing` for test projects only. Versions: NUnit 4.6.1, NUnit3TestAdapter 6.4.0, Microsoft.NET.Test.Sdk 18.13.0, TimeProvider.Testing 10.11.1, PublicApiAnalyzers 5.6.0, SourceLink.GitHub 10.0.405. `coverlet.collector` and `NUnit.Analyzers` are not used.

**Consequences:** CA1707 (underscores in names) and CA1861 are switched off for `tests/` only in `.editorconfig`, because `Method_Scenario_ExpectedResult` is the required test naming. `ConfigureAwait(false)` is enforced by CA2007 as an error in `src/` only.

## 0001: SDK pin

- **Date:** 2026-12-22
- **Phase:** 0
- **Status:** Accepted

**Context:** This machine has .NET SDKs 8, 9, 10 and 11 installed.

**Decision:** `global.json` pins 10.0.100 with `rollForward: latestFeature`, so SDK 11 is never picked. The test runner stays on VSTest so `dotnet test --filter Category=Unit` works as written in CLAUDE.md.

**Consequences:** None.
