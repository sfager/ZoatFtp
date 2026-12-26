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

## 0017: Server test containers run under `docker --init`; vsftpd image on Debian

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** The first CI run of the integration job (GitHub, ubuntu amd64) failed every vsftpd test after the first two. The new container diagnostics showed the vsftpd container had exited with code 139 (SIGSEGV) after its second client session. It ran cleanly on arm64 Docker Desktop. Pure-FTPd, including all 1 GiB round trips and active mode, passed on the same runner. Moving vsftpd from Alpine to Debian did not change the crash; running the server under Docker's init process (`HostConfig.Init`) instead of as PID 1 did, and the job passed (186 tests).

**Decision:** Every server container is created with `Init = true`. The vsftpd image stays on Debian bookworm (3.0.3), as Pure-FTPd already is, so the two servers use the same base. The root cause of the segfault (vsftpd as PID 1 on the runner's kernel) was not investigated further. Container logs, process list and exit code are written to `ZOATFTP_LOG_DIR` at teardown, and CI prints and uploads them when the job fails.

**Consequences:** Debian's vsftpd does not advertise `UTF8` or `MFMT`, so the tests that need them are skipped for it. Decision 0010's "Alpine 3.22 for vsftpd" is superseded.

## 0016: Client disposal waits for the gate for a bounded time

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** Open read and write streams and `ListAsync` enumerations hold the client's gate until disposed. A test that failed an assertion left a stream open, and `await using var client` then waited for the gate for ever.

**Decision:** `DisposeAsync` waits at most `DisconnectTimeout` (measured with `TimeProvider`) for the gate, then closes the connection anyway.

**Consequences:** Disposing a client with an abandoned stream takes up to `DisconnectTimeout` instead of hanging.

## 0015: Download and upload do not resume; `Verify` is not supported yet

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** The guide's `TransferOptions` has a `Verify` checksum option, but `HASH` is not in the Phase 2 scope. RS0026/RS0027 (PublicApiAnalyzers) also forbid an overload whose optional parameters are not the longest, which ruled out `OpenReadAsync(path, offset, FtpTransferType)` next to `OpenReadAsync(path, offset)`.

**Decision:** `DownloadAsync` and `UploadAsync` always copy a whole file; resuming uses `OpenReadAsync(path, offset)` and `OpenWriteAsync(..., WriteMode.Resume)`. Setting `TransferOptions.Verify` throws `NotSupportedException` until `HASH` is added. ASCII transfers are separate methods, `OpenAsciiReadAsync` and `OpenAsciiWriteAsync`. `VerifySize` is implemented.

**Consequences:** Callers who want resume with progress write the copy loop over the streams.

## 0014: Data connections dial the control host name through the dialer

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** A passive reply gives only a port (`EPSV`) or an address that S9 says to ignore (`PASV`). With a SOCKS5 proxy the client cannot know the proxy's view of the server's address, so it cannot use the control socket's peer address.

**Decision:** The data connection dials `options.Host` and the reply's port through `IConnectionDialer`, for direct and proxied runs alike. `PassiveAddressPolicy.UseReplyAddress` opts in to the address in a `PASV` reply.

**Consequences:** There is no DNS pinning: a host name that resolves differently for the data connection could reach a different address. The guide's S9 check protects against a server-chosen address, not against DNS.

## 0013: Active mode needs `ActiveAddress` and an opt-in peer list

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** `IConnectionDialer` returns a `Stream`, so the client cannot read the local address of the control socket for `PORT` and `EPRT`. The guide's S9 requires the data peer to be the control peer. That fails whenever NAT or Docker makes the server connect from another address; the integration run on Linux shows it (the container connects from its own address, not the published 127.0.0.1).

**Decision:** Active modes require `FtpClientOptions.ActiveAddress`, and are rejected with a proxy. `ActiveAllowedPeers` is an opt-in list of extra addresses allowed to connect; it is empty by default, so S9 stays on. Each entry is logged as a warning (`ActivePeerAllowed`) at connect. A rejected peer is logged and ignored, and the listener keeps waiting until `DataConnectTimeout`. `PORT` rejects IPv6 addresses with a `ValidationException`.

**Consequences:** The integration tests supply the container address in `ActiveAllowedPeers`. This is a test setup choice, not a weaker default.

## 0012: ABOR sends NOOP only after the first reply

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** A `226` after `ABOR` is ambiguous: it may close the transfer that finished just before `ABOR` arrived, or answer `ABOR` itself (RFC 959 §4.1.3, §5.4). The first design sent `ABOR` and `NOOP` together, with `NOOP`'s `200` as the end marker. vsftpd discards a command that arrives with `ABOR`, so the `200` never came; the abort timed out after `AbortTimeout` in about one run in three (seen in the integration tests: `426`, `226`, then silence).

**Decision:** Send `ABOR`, read the first reply, send `NOOP`, then read until `200` (at most four replies). If no `200` arrives within `AbortTimeout`, the control connection is faulted. The data socket is closed before `ABOR`. Cancelling a stream never faults the control connection by itself.

**Consequences:** Pure-FTPd and vsftpd both resynchronize. The unit transcripts show the order.

## 0011: Resolve relative `CreateDirectoryAsync` paths against the start directory

- **Date:** 2026-12-23
- **Phase:** 2
- **Status:** Accepted

**Context:** Creating `a/b` with `createParents` probes each segment with `CWD`. A successful probe changes the working directory, so the next relative probe looked in the wrong place (found by the shared contract test against both servers).

**Decision:** Relative paths are combined with the start directory from `PWD` before probing, and the client returns to that directory afterwards.

**Consequences:** `FtpClientTests.CreateDirectoryAsync_RelativePathWithExistingParent_*` covers it.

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
