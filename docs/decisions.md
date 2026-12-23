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

## 0010: Integration test servers and images

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** Phase 1 needs vsftpd, Pure-FTPd and a SOCKS5 proxy in Docker, on Apple silicon and on CI. The guide names Testcontainers but no images.

**Decision:** `tests/ZoatFtp.IntegrationTests` builds its own images from Dockerfiles in `Docker/`, so every image is multi-architecture and pinned: Alpine 3.22 for vsftpd and Dante, Debian bookworm for Pure-FTPd (Alpine's Pure-FTPd build answers `NOOP` and `FEAT` with 500). The Pure-FTPd container adds the `SYS_NICE`, `DAC_READ_SEARCH` and `SYS_RESOURCE` capabilities, which it keeps after dropping root. Dante runs without authentication on a private Docker network; the client reaches the FTP server by network alias through the proxy. Debian's Pure-FTPd has no charset options and does not advertise UTF8, so that one test is skipped for it. No data connections exist in Phase 1, so passive ports are not published.

**Consequences:** RFC 1929 against a real proxy is not covered, only by the unit tests. Phase 2 must publish the passive port range for direct runs.

## 0009: Phase 1 scope boundaries

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** `FtpClient` must implement `IFileTransferClient`, but listings and transfers need Phase 2 data connections. `RenameAsync(overwrite)` and recursive delete need to know whether a path is a directory.

**Decision:** `FtpClient` implements the full interface now. `ListAsync`, `GetItemAsync`, `ExistsAsync`, `OpenReadAsync`, `OpenWriteAsync`, `DownloadAsync` and `UploadAsync` throw `NotSupportedException` until Phase 2, as does `DeleteDirectoryAsync(recursive: true)`. `RenameAsync(overwrite: true)` deletes the target only after `RNTO` fails with 550 and `SIZE` confirms a file; directory targets are not replaced until `MLST` exists. `GetFileSizeAsync`, `GetModifiedTimeAsync` and `NoopAsync` are public on `FtpClient` only, not on the common interface. `CreateDirectoryAsync(createParents)` probes with `CWD` and restores the working directory afterwards.

**Consequences:** Phase 2 replaces the throwing members and the SIZE-only existence check.

## 0008: SOCKS5 credential warning is logged by `FtpClient`

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** The guide puts `Socks5Dialer` in `ZoatFtp.Abstractions`, which has no dependencies, and also asks for a Warning when proxy credentials go to a non-loopback proxy. Abstractions has no logger.

**Decision:** `FtpClient` logs the warning (event 1001) when it connects. Abstractions stays dependency-free. A `Socks5Dialer` is created per client, so `Local` DNS mode resolves each name once per session and reuses the address.

**Consequences:** Every client package that uses a proxy repeats the check. If that grows, move it to a shared helper package.

## 0007: No `System.IO.Pipelines` in Phase 1

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** "Performance and memory" says to read control lines with `System.IO.Pipelines`. That package is not on the guide's dependency list, and CLAUDE.md requires asking before adding one.

**Decision:** `FtpControlConnection` frames lines with its own 8 KiB buffer over the stream, byte by byte, so it can strip Telnet IAC sequences and cap reply size. SOCKS5 reads use exact-length reads and no buffering. This keeps the stream state simple for the Phase 3 TLS upgrade (`BufferedByteCount` must be 0).

**Consequences:** Ask Stephen before using Pipelines for SFTP packet reading in Phase 6.

## 0006: Reply handling choices where the guide is ambiguous

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** The "Replies" section says 5xx maps to `FtpCommandException`; the Exceptions table says 550 and 450 raise `RemoteUnavailableException`, 530 and 532 after login raise `RemoteAccessDeniedException`. RFC 7151 §3.3 says what to do when `HOST` is refused.

**Decision:** The Exceptions table wins: 550 gives `RemoteUnavailableException`, 450 the same with `IsTransient` true, 530 and 532 after login `RemoteAccessDeniedException`, 530 during login `AuthenticationFailedException`, 421 anywhere `ConnectionLostException`, and everything else `FtpCommandException`. For `HOST`, 500 or 502 means continue without it (RFC 7151 §3.3); any other error terminates. A timeout, a cancelled command or a protocol violation leaves the reply stream out of step, so the state becomes `Faulted`. Telnet negotiation in replies is stripped, not answered.

**Consequences:** `RemoteNotFoundException` stays unused until Phase 2 can confirm absence with `MLST` or `SIZE`.

## 0005: `FtpClientOptions` surface and test-only API tooling

- **Date:** 2026-12-23
- **Phase:** 1
- **Status:** Accepted

**Context:** The guide names `SendHost`, `FallbackEncoding`, `KeepAliveInterval`, `AllowMdtmWrite` and the S1 suppression flag but does not define the class. Stephen accepted the plan's recommendation on credentials.

**Decision:** `FtpClientOptions : FileTransferClientOptions` adds `Credentials` (`FtpCredentials`: user name plus a fixed password or a `Func<ValueTask<string>>`, default anonymous), `Account`, `SendHost`, `FallbackEncoding` (Latin-1), `KeepAliveInterval` (60 s, a background `NOOP` timer on the injected `TimeProvider`), `Encryption` (only `None` until Phase 3), `SuppressPlaintextWarning` and `AllowMdtmWrite`. Added `Microsoft.Extensions.Logging.Abstractions` 10.0.16 (listed in the guide) and prepared `Testcontainers` 4.17.0 (listed in the guide's tooling). `scripts/update-public-api.sh` fills `PublicAPI.Unshipped.txt` from RS0016 diagnostics when `dotnet format` does not.

**Consequences:** Phase 3 adds `Encryption` values and TLS options.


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
