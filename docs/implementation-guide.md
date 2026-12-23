# ZoatFtp Implementation Guide

December 23, 2026 · Stephen Fager

Exported from the [ZoatFtp Implementation Guide](https://claude.ai/artifact/J44oBAt1fqFRwvZgGEPZib) doc.

## Purpose and how to use this guide

This guide specifies an async-first .NET 10 client library that speaks FTP, FTPS (explicit and implicit) and SFTP behind one common API. Every protocol behavior traces to a named RFC or draft section. Claude Code builds it phase by phase from the Build plan section.

Rules for Claude Code when working from this guide:

1. Work one phase at a time. Do not start a phase until the previous phase's acceptance criteria pass.
2. When this guide and an RFC disagree, the RFC wins for wire behavior; record the discrepancy as a comment in the doc and in `docs/decisions.md`.
3. Cite the governing RFC section in an XML doc comment on every class that implements wire behavior, for example `/// <remarks>RFC 959 §4.2 reply codes.</remarks>`.
4. Never weaken a security default (certificate validation, host key verification, TLS version floor) to make a test pass. Use test fixtures that supply trusted certificates and known host keys instead.
5. Ask before adding any NuGet dependency not listed in the Solution and project layout section.
6. Tests use NUnit with the Arrange / Act / Assert pattern.

Library name: **ZoatFtp** (packages and root namespace `ZoatFtp.*`). Repository: [github.com/sfager/ZoatFtp](https://github.com/sfager/ZoatFtp).

## Scope, goals and non-goals

Version 1 ships three clients with feature parity on the common operations; protocol-specific features are exposed through protocol-specific types.

**Goals**

- Target `net10.0` only, C# 14, nullable enabled, warnings as errors.
- One common interface (`IFileTransferClient`) for connect, list, stat, upload, download, delete, rename, mkdir, rmdir and resume.
- Stream-based transfers: no file-system coupling in the core; file helpers are thin extensions.
- Fully async with `CancellationToken` on every I/O method; no sync-over-async.
- IPv4 and IPv6 for every protocol.
- Secure by default: TLS 1.2+ with certificate validation on; SSH host key verification required.
- Trimming- and Native AOT-compatible (`IsAotCompatible=true`), no reflection-based serialization.
- `Microsoft.Extensions.Logging` and `Microsoft.Extensions.DependencyInjection` integration in a separate package.

**Non-goals for v1**

- Server implementations of any protocol.
- FTP site-to-site (FXP) transfers, block and compressed transfer modes (`MODE B`/`MODE C`), and record structure (`STRU R`/`STRU P`).
- SCP, SSH shell and exec channels, and SSH port forwarding.
- SFTP versions 0 to 2, SFTP text-mode transfers, file and byte-range locking, and ACL editing. Versions 3 to 6 are supported without these features.
- Kerberos/GSSAPI security mechanisms (RFC 2228 `AUTH GSSAPI`, RFC 4462).
- Directory synchronization or mirroring engines; callers build these on top of the API.

## Standards reference

The library implements the standards below. **Required** means v1 must implement it and test it. **When advertised** means use it if the server's `FEAT`, `EXT_INFO` or SFTP extension list offers it, and fall back if not. **Optional** means opt-in by the caller. **Reference** documents give guidance only.

### FTP

| Standard | Covers | Level |
| --- | --- | --- |
| [RFC 959](https://www.rfc-editor.org/rfc/rfc959) | Core protocol: commands, reply codes, data connections, TYPE/MODE/STRU | Required |
| [RFC 1123 §4.1](https://www.rfc-editor.org/rfc/rfc1123#section-4.1) | Corrections to RFC 959: PASV required, multi-line replies, Telnet handling | Required |
| [RFC 2389](https://www.rfc-editor.org/rfc/rfc2389) | `FEAT` and `OPTS` feature negotiation | Required |
| [RFC 2428](https://www.rfc-editor.org/rfc/rfc2428) | `EPSV` and `EPRT` for IPv6 and NAT | Required |
| [RFC 3659](https://www.rfc-editor.org/rfc/rfc3659) | `SIZE`, `MDTM`, `REST STREAM`, `MLST`/`MLSD`, TVFS | Required when advertised |
| [RFC 2640](https://www.rfc-editor.org/rfc/rfc2640) | Internationalization: UTF-8 pathnames, `LANG` | Required when advertised (UTF-8); Optional (`LANG`) |
| [RFC 7151](https://www.rfc-editor.org/rfc/rfc7151) | `HOST` command for virtual hosts | Optional |
| [draft-somers-ftp-mfxx](https://datatracker.ietf.org/doc/html/draft-somers-ftp-mfxx) | `MFMT` to set modification time | When advertised |
| [draft-bryan-ftpext-hash](https://datatracker.ietf.org/doc/html/draft-bryan-ftpext-hash) | `HASH` for server-side checksums | When advertised |
| [RFC 2577](https://www.rfc-editor.org/rfc/rfc2577) | FTP security considerations (bounce attack, PASV hijack) | Reference |
| [RFC 1579](https://www.rfc-editor.org/rfc/rfc1579) | Firewall-friendly FTP (passive by default) | Reference |

### FTPS

| Standard | Covers | Level |
| --- | --- | --- |
| [RFC 2228](https://www.rfc-editor.org/rfc/rfc2228) | Security extensions: `AUTH`, `PBSZ`, `PROT`, `CCC` | Required |
| [RFC 4217](https://www.rfc-editor.org/rfc/rfc4217) | FTP over TLS: `AUTH TLS`, data channel protection, session reuse | Required |
| [RFC 8446](https://www.rfc-editor.org/rfc/rfc8446) / [RFC 5246](https://www.rfc-editor.org/rfc/rfc5246) | TLS 1.3 / TLS 1.2 (through `SslStream`) | Required |
| [RFC 8996](https://www.rfc-editor.org/rfc/rfc8996) | Deprecates TLS 1.0 and 1.1: never offer them | Required |
| [RFC 6066 §3](https://www.rfc-editor.org/rfc/rfc6066#section-3) | Server Name Indication | Required |
| [RFC 9525](https://www.rfc-editor.org/rfc/rfc9525) | Server identity checks against the certificate | Required |
| [RFC 9325](https://www.rfc-editor.org/rfc/rfc9325) (BCP 195) | Recommendations for secure TLS use | Reference |
| Implicit FTPS, port 990 | Legacy mode, TLS from the first byte; not standardized, but IANA registers port 990 | Optional |

### SFTP and SSH

| Standard | Covers | Level |
| --- | --- | --- |
| [draft-ietf-secsh-filexfer-02](https://datatracker.ietf.org/doc/html/draft-ietf-secsh-filexfer-02) | SFTP protocol version 3, the version OpenSSH implements | Required |
| [draft-ietf-secsh-filexfer-13](https://datatracker.ietf.org/doc/html/draft-ietf-secsh-filexfer-13) | SFTP version 6. Draft 04 defines version 4 and draft 05 defines version 5 | Required (native provider) |
| [OpenSSH PROTOCOL](https://github.com/openssh/openssh-portable/blob/master/PROTOCOL) | SFTP extensions (`posix-rename@openssh.com`, `statvfs@openssh.com`, `fsync@openssh.com`, `hardlink@openssh.com`, `limits@openssh.com`), strict KEX | When advertised; strict KEX Required |
| [RFC 4250](https://www.rfc-editor.org/rfc/rfc4250) / [4251](https://www.rfc-editor.org/rfc/rfc4251) | SSH assigned numbers and architecture | Required |
| [RFC 4253](https://www.rfc-editor.org/rfc/rfc4253) | Transport layer: version exchange, binary packets, KEX, rekey | Required |
| [RFC 4252](https://www.rfc-editor.org/rfc/rfc4252) | User authentication: `publickey`, `password`, `none` | Required |
| [RFC 4256](https://www.rfc-editor.org/rfc/rfc4256) | `keyboard-interactive` authentication | Required |
| [RFC 4254](https://www.rfc-editor.org/rfc/rfc4254) | Connection protocol: channels, `subsystem` request, window flow control | Required |
| [RFC 4344](https://www.rfc-editor.org/rfc/rfc4344) | `aes*-ctr` ciphers and rekey limits | Required |
| [RFC 5656](https://www.rfc-editor.org/rfc/rfc5656) | ECDH key exchange and ECDSA host keys on NIST curves | Required |
| [RFC 6668](https://www.rfc-editor.org/rfc/rfc6668) | `hmac-sha2-256` and `hmac-sha2-512` | Required |
| [RFC 8268](https://www.rfc-editor.org/rfc/rfc8268) | `diffie-hellman-group14-sha256`, `group16-sha512` | Required |
| [RFC 4419](https://www.rfc-editor.org/rfc/rfc4419) | Diffie-Hellman group exchange | Required |
| [RFC 8308](https://www.rfc-editor.org/rfc/rfc8308) | Extension negotiation (`ext-info-c`, `server-sig-algs`) | Required |
| [RFC 8332](https://www.rfc-editor.org/rfc/rfc8332) | `rsa-sha2-256` and `rsa-sha2-512` signatures | Required |
| [RFC 8709](https://www.rfc-editor.org/rfc/rfc8709) | `ssh-ed25519` host and user keys | Required |
| [RFC 8731](https://www.rfc-editor.org/rfc/rfc8731) | `curve25519-sha256` key exchange | Required |
| [RFC 5647](https://www.rfc-editor.org/rfc/rfc5647) | AES-GCM in SSH (implement as `aes*-gcm@openssh.com`) | Required |
| [RFC 9142](https://www.rfc-editor.org/rfc/rfc9142) | Key exchange method recommendations (what to offer, what to drop) | Reference |
| [RFC 4716](https://www.rfc-editor.org/rfc/rfc4716) | SSH public key file format | Required |
| OpenSSH `PROTOCOL.key`, `PROTOCOL.chacha20poly1305` | OpenSSH private key format; `chacha20-poly1305@openssh.com` cipher | Required |
| [RFC 4255](https://www.rfc-editor.org/rfc/rfc4255) | SSHFP host key fingerprints in DNS | Optional |
| [RFC 10042](https://www.rfc-editor.org/info/rfc10042/) | `mlkem768x25519-sha256` post-quantum hybrid key exchange | Required |

### Proxy

| Standard | Covers | Level |
| --- | --- | --- |
| [RFC 1928](https://www.rfc-editor.org/rfc/rfc1928) | SOCKS5: method negotiation, `CONNECT`, address types, reply codes | Required for `CONNECT`; `BIND`, `UDP ASSOCIATE` and GSSAPI are not implemented |
| [RFC 1929](https://www.rfc-editor.org/rfc/rfc1929) | Username and password authentication for SOCKS5 | Required |

## Solution and project layout

The solution splits into seven shippable packages, so an FTP-only consumer never pulls in SSH cryptography and an SFTP consumer pulls in only the SSH provider they choose.

```text
ZoatFtp/
├─ global.json                     # pin .NET 10 SDK, rollForward: latestFeature
├─ ZoatFtp.slnx
├─ Directory.Build.props           # net10.0, LangVersion 14, Nullable, TreatWarningsAsErrors, IsAotCompatible
├─ Directory.Packages.props        # central package management
├─ LICENSE                         # MIT
├─ THIRD-PARTY-NOTICES.md          # BouncyCastle and SSH.NET licenses
├─ .editorconfig
├─ .github/workflows/             # ci.yml (pull requests), interop.yml (nightly), release.yml (version tags)
├─ docs/
│  ├─ decisions.md                 # running ADR log
│  └─ conformance.md               # RFC section -> class -> test map
├─ src/
│  ├─ ZoatFtp.Abstractions/
│  ├─ ZoatFtp.Ftp/                  # FTP + FTPS
│  ├─ ZoatFtp.Ssh.Abstractions/     # SSH provider contracts
│  ├─ ZoatFtp.Ssh/                  # native SSH-2 provider
│  ├─ ZoatFtp.Ssh.SshNet/           # SSH.NET provider
│  ├─ ZoatFtp.Sftp/                 # SftpClient and SFTP v3 to v6 codecs
│  └─ ZoatFtp.Extensions.DependencyInjection/
├─ tests/
│  ├─ ZoatFtp.Ftp.Tests/
│  ├─ ZoatFtp.Ssh.Tests/
│  ├─ ZoatFtp.Ssh.SshNet.Tests/
│  ├─ ZoatFtp.Sftp.Tests/
│  ├─ ZoatFtp.IntegrationTests/     # Testcontainers against real servers
│  └─ ZoatFtp.TestKit/              # scripted fake servers, transcript replay
└─ bench/
   └─ ZoatFtp.Benchmarks/
```

| Package | Contains | Dependencies |
| --- | --- | --- |
| `ZoatFtp.Abstractions` | `IFileTransferClient`, models, options base, exception hierarchy, direct and SOCKS5 dialers | None |
| `ZoatFtp.Ftp` | `FtpClient`, reply parser, listing parsers, TLS upgrade | Abstractions, `Microsoft.Extensions.Logging.Abstractions` |
| `ZoatFtp.Ssh.Abstractions` | `ISftpSessionProvider`, `ISshConnectionProvider`, `SshConnectionOptions`, credentials, `IHostKeyVerifier` and the built-in verifiers | Abstractions |
| `ZoatFtp.Sftp` | `SftpClient`, SFTP v3 to v6 packet codecs, request pipeline, `SubsystemSftpSessionProvider` | Abstractions, Ssh.Abstractions, Logging.Abstractions |
| `ZoatFtp.Ssh` | `NativeSshProvider`: transport, KEX, ciphers, MACs, user auth, channels, key file readers | Ssh.Abstractions, Sftp, Logging.Abstractions, `BouncyCastle.Cryptography` (X25519, Ed25519, ChaCha20, Poly1305, and ML-KEM as a fallback only) |
| `ZoatFtp.Ssh.SshNet` | `SshNetProvider`: wrapper around SSH.NET | Ssh.Abstractions, `SSH.NET` |
| `ZoatFtp.Extensions.DependencyInjection` | `AddZoatFtp()`, options binding, `IFileTransferClientFactory` | Abstractions, Ftp, Sftp, Ssh.Abstractions, `Microsoft.Extensions.Options`; no SSH provider |

Test and build tooling: NUnit, NUnit3TestAdapter, Microsoft.NET.Test.Sdk, Testcontainers, BenchmarkDotNet, Microsoft.CodeAnalysis.PublicApiAnalyzers (tracks the public surface in `PublicAPI.Shipped.txt`), Microsoft.SourceLink.GitHub.

The .NET 10 base class library has no X25519 or Ed25519 type, and OpenSSH's `chacha20-poly1305@openssh.com` is not the RFC 8439 AEAD that `System.Security.Cryptography.ChaCha20Poly1305` implements (it uses two keys and encrypts the length field separately). `ZoatFtp.Ssh` therefore takes BouncyCastle for X25519, Ed25519, raw ChaCha20 and Poly1305, and for ML-KEM where the platform lacks it, only. Everything else (AES-CTR built on `Aes` ECB, `AesGcm`, `ECDiffieHellman`, `ECDsa`, `RSA`, `HMACSHA256/512`, `MLKem`) comes from `System.Security.Cryptography`.

### License and packaging

ZoatFtp is MIT-licensed and ships as private NuGet packages on GitHub Packages, at `https://nuget.pkg.github.com/sfager/index.json`.

- **License:** put the MIT text in `LICENSE` and set `PackageLicenseExpression` to `MIT` in `Directory.Build.props`. Check that every new dependency’s license is compatible with MIT.
- **Package metadata:** set `RepositoryUrl` to `https://github.com/sfager/ZoatFtp` so GitHub links each package to the repo. All seven packages share one version number.
- **Symbols:** set `DebugType` to `embedded`. Do not rely on `.snupkg` symbol packages with this registry.
- **Publishing:** `release.yml` runs on `v*` tags, runs the tests, packs, then pushes with the built-in `GITHUB_TOKEN` and `packages: write` permission. After the first publish, confirm that each package’s visibility is Private.
- **Consuming:** developers need a classic personal access token with `read:packages`. Keep it in the user-level NuGet config or a secret store, never in the repo.
- **Feeds:** consumers also need nuget.org for BouncyCastle, SSH.NET and the Microsoft packages. Use package source mapping to pin `ZoatFtp.*` to the GitHub feed.

Source: [GitHub’s NuGet registry documentation](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry).

## Public API design

All three clients implement one interface; callers who need protocol-specific features cast to `FtpClient` or `SftpClient`, or use those types directly.

### Common interface

```csharp
namespace ZoatFtp;

public interface IFileTransferClient : IAsyncDisposable
{
    TransferProtocol Protocol { get; }            // Ftp, Ftps, Sftp
    ConnectionState State { get; }
    ClientCapabilities Capabilities { get; }      // filled after ConnectAsync from FEAT / SFTP extensions

    ValueTask ConnectAsync(CancellationToken ct = default);
    ValueTask DisconnectAsync(CancellationToken ct = default);   // QUIT / SSH_MSG_DISCONNECT

    IAsyncEnumerable<RemoteItem> ListAsync(string path, CancellationToken ct = default);
    ValueTask<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default);
    ValueTask<bool> ExistsAsync(string path, CancellationToken ct = default);

    ValueTask<Stream> OpenReadAsync(string path, long offset = 0, CancellationToken ct = default);
    ValueTask<Stream> OpenWriteAsync(string path, WriteMode mode = WriteMode.Create, long offset = 0, CancellationToken ct = default);
    ValueTask<TransferResult> DownloadAsync(string remotePath, Stream destination, TransferOptions? options = null, CancellationToken ct = default);
    ValueTask<TransferResult> UploadAsync(Stream source, string remotePath, TransferOptions? options = null, CancellationToken ct = default);

    ValueTask DeleteFileAsync(string path, CancellationToken ct = default);
    ValueTask CreateDirectoryAsync(string path, bool createParents = false, CancellationToken ct = default);
    ValueTask DeleteDirectoryAsync(string path, bool recursive = false, CancellationToken ct = default);
    ValueTask RenameAsync(string from, string to, bool overwrite = false, CancellationToken ct = default);
    ValueTask SetModifiedTimeAsync(string path, DateTimeOffset time, CancellationToken ct = default);

    ValueTask<string> GetWorkingDirectoryAsync(CancellationToken ct = default);
    ValueTask SetWorkingDirectoryAsync(string path, CancellationToken ct = default);
}
```

### Models

| Type | Shape | Notes |
| --- | --- | --- |
| `RemoteItem` | `sealed record`: `Name`, `FullPath`, `Kind`, `Size` (long?), `Modified` (DateTimeOffset?), `Created` (DateTimeOffset?), `Permissions` (UnixFileMode?), `Owner`, `Group`, `LinkTarget`, `RawListing` | Nullable fields mean the server did not report them; never guess |
| `RemoteItemKind` | `File`, `Directory`, `SymbolicLink`, `Other` |  |
| `WriteMode` | `Create` (fail if exists), `Overwrite`, `Append`, `Resume` | `Resume` reads remote size and continues from it |
| `TransferOptions` | `IProgress<TransferProgress>? Progress`, `int BufferSize` (default 128 KiB), `bool VerifySize`, `ChecksumAlgorithm? Verify` | Checksum verify only when the server offers `HASH` or an SFTP hash extension |
| `TransferResult` | `BytesTransferred`, `Elapsed`, `Resumed`, `Verified` |  |
| `ClientCapabilities` | Flags: `Resume`, `MachineListing`, `SetModifiedTime`, `AtomicRename`, `Checksum`, `Utf8Paths`, `ConcurrentOperations` | Callers check before relying on a feature |

### Construction

- Each client takes a protocol-specific options object: `new FtpClient(FtpClientOptions, ILogger<FtpClient>?)` and `new SftpClient(ISftpSessionProvider, SftpClientOptions, ILogger<SftpClient>?)`.
- `FileTransferClient.Create(Uri, ICredentials, …)` maps URI schemes: `ftp://` plain, `ftpes://` explicit FTPS, `ftps://` implicit FTPS, `sftp://` SFTP. This matches FileZilla’s conventions.
- Options are validated in the constructor with `ValidationException` naming the property.

### Concurrency contract

- One `FtpClient` owns one control connection and runs one command at a time. An open read or write stream holds the client's gate until it is disposed; other calls wait on the gate rather than fail.
- `SftpClient` multiplexes requests over one channel and sets `ConcurrentOperations`. Multiple open streams are allowed.
- No instance is shared across threads without the gate; the gate is a `SemaphoreSlim(1,1)` acquired with the caller's `CancellationToken`.
- Callers needing parallel FTP transfers create several clients; `ZoatFtp.Extensions.DependencyInjection` supplies an optional `FileTransferClientPool`.

### Paths

Remote paths are always `/`-separated strings. A static `RemotePath` class provides `Combine`, `GetDirectoryName`, `GetFileName` and `Normalize`. The library never passes a path through `System.IO.Path`, which is OS-dependent.

### Architecture

```mermaid
flowchart TB
    API["IFileTransferClient<br/>ZoatFtp.Abstractions"]
    subgraph FTP["ZoatFtp.Ftp"]
        FC["FtpClient"]
        CC["FtpControlConnection"]
        DC["FtpDataConnectionFactory"]
        TLS["SslStream (FTPS only)"]
    end
    subgraph SFTP["ZoatFtp.Sftp + one SSH provider package"]
        SC["SftpClient"]
        P["ISftpSessionProvider (plug-in point)"]
        N["ZoatFtp.Ssh<br/>own SSH-2 stack, SFTP v3 to v6"]
        S["ZoatFtp.Ssh.SshNet<br/>SSH.NET, SFTP v3 only"]
    end
    D["IConnectionDialer<br/>direct TCP or SOCKS5"]
    API --> FC
    API --> SC
    FC --> CC
    FC --> DC
    CC --> TLS
    DC --> TLS
    TLS --> D
    SC --> P
    P --> N
    P --> S
    N --> D
    S --> NET["SSH.NET's own sockets and SOCKS5"]
```

FTP components sit side by side under `FtpClient`. `SftpClient` sees only `ISftpSessionProvider`, so the SSH-2 implementation below it can be swapped.

## FTP implementation

`FtpClient` implements RFC 959 as corrected by RFC 1123, negotiates extensions with `FEAT`, and prefers the RFC 3659 and RFC 2428 commands whenever the server advertises them.

### Internal components

| Class | Responsibility | Governing text |
| --- | --- | --- |
| `FtpControlConnection` | Socket, line framing, command send, reply read, TLS upgrade hook | RFC 959 §4, RFC 1123 §4.1.2.10 |
| `FtpReplyParser` | Single- and multi-line replies into `FtpReply(int Code, IReadOnlyList<string> Lines)` | RFC 959 §4.2 |
| `FtpFeatureSet` | Parses the `211` FEAT body; exposes `Has("MLST")`, MLST facts, `REST STREAM`, `UTF8`, `EPSV`, `HASH` algorithms | RFC 2389 §3 |
| `FtpDataConnectionFactory` | Opens passive or active data connections, applies TLS when `PROT P` | RFC 959 §3.2, RFC 2428, RFC 4217 §9 |
| `MlsxParser` | `MLSD` and `MLST` fact lines into `RemoteItem` | RFC 3659 §7 |
| `UnixListParser`, `DosListParser` | `LIST` fallback formats; `IFtpListParser` for custom formats | De facto formats |
| `FtpPathQuoting` | `257` reply path extraction with doubled-quote unescaping | RFC 959 Appendix II |

### Replies

- A reply is a three-digit code and text ending CRLF. A multi-line reply starts `ddd-` and ends at the first line that starts with the same code followed by a space. Intermediate lines may start with digits and must not end the reply early.
- Classify by first digit: `1` preliminary, `2` completion, `3` intermediate, `4` transient failure, `5` permanent failure.
- `4xx` maps to `FtpCommandException` with IsTransient true; `5xx` to `FtpCommandException`; `421` at any point closes the session and raises `ConnectionLostException`.
- Cap a reply at 1,000 lines and 64 KiB; exceeding the cap raises `ProtocolViolationException`.
- Strip Telnet IAC sequences from replies. When sending, double any 0xFF byte in arguments.

### Connect and log in

1. Open TCP to `Host:Port` (21 default; 990 for implicit FTPS). For implicit FTPS, run the TLS handshake now (see FTPS section).
2. Read the greeting. `120` means wait for a following `220`; `220` proceeds; `421` fails.
3. If `FtpClientOptions.SendHost` is set, send `HOST <name>` (RFC 7151) before `USER`.
4. For explicit FTPS, send `AUTH TLS` now (see FTPS section).
5. `USER` → `230` (done), `331` (send `PASS`), or `332` (send `ACCT`). `PASS` → `230` or `332`.
6. `FEAT` → parse `211`; a `500`/`502` means no extensions.
7. If `UTF8` is advertised, send `OPTS UTF8 ON` and switch the control encoding to UTF-8; otherwise use `FtpClientOptions.FallbackEncoding` (Latin-1 default).
8. If `MLST` is advertised, send `OPTS MLST type;size;modify;perm;unix.mode;unix.owner;unix.group;` to request the facts the client parses.
9. `TYPE I`, then `PWD` to record the initial directory.

### Data connections

The default mode is `Auto`: try `EPSV`, fall back to `PASV` on `500`/`502`, and remember the result for the session.

- **EPSV** (RFC 2428 §3): parse `229 … (|||port|)`; connect to the control server’s address on that port. With a proxy, follow the SOCKS5 section instead of reading the socket’s peer address.
- **PASV** (RFC 959 §4.1.2): parse `227` six numbers. By default ignore the returned IP and connect to the control server’s address; the returned address is often a private NAT address and trusting it enables PASV redirection (RFC 2577 §3). `PassiveAddressPolicy.UseReplyAddress` opts back in.
- **Active** (`EPRT` RFC 2428 §2, `PORT` RFC 959): listen on an address from `ActivePortRange`; send `EPRT |1|a.b.c.d|port|` or `|2|ipv6|port|`; accept with `DataConnectTimeout`; reject a connection from any IP other than the control peer. Not available through a proxy.
- IPv6 control connections always use `EPSV`/`EPRT`; `PASV`/`PORT` are IPv4-only.

Transfer sequence for every data command (`RETR`, `STOR`, `APPE`, `LIST`, `MLSD`, `NLST`):

1. `EPSV`/`PASV` (or `EPRT`/`PORT`) and, if resuming, `REST <offset>` → `350`.
2. Connect the data socket (passive) before sending the transfer command.
3. Send the command; expect `125` or `150`. `425`, `426`, `450`, `451`, `550`, `552`, `553` are failures.
4. Apply TLS to the data socket if `PROT P` is in effect.
5. Move bytes until EOF (download) or until the caller disposes the stream (upload); for uploads, the client closes the data connection to signal end of file.
6. Read the final reply: `226` or `250` is success.

### Transfer type and resume

- Default `TYPE I` (binary). `TYPE A` is available per transfer; the client then converts between CRLF and the caller's line endings (RFC 959 §3.1.1.1).
- Only `MODE S` and `STRU F` are supported.
- Download resume uses `REST <offset>` + `RETR` and requires `REST STREAM` in FEAT (RFC 3659 §5). Upload resume uses `SIZE` to find the offset, then `APPE` (or `REST` + `STOR` when advertised).
- `SIZE` is only trusted in `TYPE I` (RFC 3659 §4).

### Abort and cancellation

Cancelling an in-flight transfer sends `ABOR` (RFC 959 §4.1.3), closes the data socket, then reads up to two replies (`426` then `226`, or a single `225`/`226`) within `AbortTimeout`. If the replies do not arrive in time, the client closes the control connection and moves to `State = Faulted`.

### Listing and metadata

- `ListAsync` uses `MLSD` when `MLST` is advertised; it skips `cdir` and `pdir` entries and parses `modify` as UTC `YYYYMMDDHHMMSS[.sss]`. Fact names are case-insensitive.
- Otherwise it uses `LIST` and tries `UnixListParser` then `DosListParser`. Lines no parser accepts become `RemoteItemKind.Other` with `RawListing` set, logged at Debug.
- Unix listings show `Mon dd HH:mm` for recent files: assume the current year, and use the previous year if that lands more than one day in the future.
- `GetItemAsync` uses `MLST` (reply on the control channel), else `SIZE` + `MDTM`, else a `LIST` of the parent filtered by name.
- `SetModifiedTimeAsync` uses `MFMT` when advertised; otherwise it throws `NotSupportedException`. The two-argument `MDTM` some servers accept is non-standard and only used when `FtpClientOptions.AllowMdtmWrite` is set.

### Command map

| Operation | Commands | Success codes |
| --- | --- | --- |
| Delete file | `DELE` | `250` |
| Create directory | `MKD` | `257` |
| Delete directory | `RMD` | `250` |
| Rename | `RNFR` then `RNTO` | `350`, then `250` |
| Change / print directory | `CWD` / `PWD` | `250` / `257` |
| Size / modified time | `SIZE` / `MDTM` | `213` |
| Checksum | `HASH` (after `OPTS HASH <algo>`) | `213` |
| Keep-alive | `NOOP` | `200` |
| Disconnect | `QUIT` | `221` |

Recursive create and delete run client-side: walk the tree and issue the single commands above. Rename with `overwrite: true` deletes the target first only when `RNTO` fails with `550` and the target exists.

### Keep-alive

- Enable TCP keep-alive on control and data sockets.
- Send `NOOP` when the control connection has been idle for `KeepAliveInterval` (default 60 s) between commands.
- During long transfers, sending `NOOP` on the control channel is off by default because many servers queue the replies. When `KeepAliveDuringTransfer` is on, count the `NOOP`s sent and read that many `200` replies after the transfer's final reply.

## FTPS implementation

FTPS reuses `FtpClient` with `FtpClientOptions.Encryption` set to `Explicit` or `Implicit`; TLS is applied with `SslStream` on the control socket and on every data socket.

### Explicit FTPS (RFC 4217)

1. After the `220` greeting, send `AUTH TLS` (RFC 4217 §4). Expect `234`.
2. Any other reply fails the connection with `SecurityNegotiationException`. The client never silently continues in plaintext. `AUTH SSL` is sent only when `UseLegacyAuthSsl` is set.
3. Wrap the control socket in `SslStream` and authenticate as the TLS client.
4. Log in as in the FTP section.
5. Send `PBSZ 0` (expect `200`), then `PROT P` (expect `200`) (RFC 4217 §8–9). `PROT C` is sent instead only when `DataProtection = Clear`. `PROT S` and `PROT E` are not supported.

### Implicit FTPS

Connect to port 990 by default and run the TLS handshake before reading the greeting. Then log in and send `PBSZ 0` / `PROT P` as above. No `AUTH` command is sent. This mode is legacy and not defined by an RFC; it exists for servers that require it.

### TLS settings

| Setting | Default | Notes |
| --- | --- | --- |
| `TargetHost` | `Host` from options | Sent as SNI (RFC 6066) and checked against the certificate (RFC 9525) |
| `EnabledSslProtocols` | `Tls12 \| Tls13` | TLS 1.0 and 1.1 cannot be enabled (RFC 8996) |
| Certificate validation | OS chain validation plus hostname check | Options add custom trust (`X509ChainPolicy.CustomTrustStore`) or SPKI SHA-256 pinning |
| `AcceptAnyCertificate` | `false` | Exists for tests; logs a Warning on every connect when `true` |
| Revocation | `X509RevocationMode.Online` | Configurable to `Offline` or `NoCheck` |
| Client certificate | None | `ClientCertificates` collection or a selection callback |
| Cipher policy | OS default | `CipherSuitesPolicy` exposed on Linux only, as .NET supports it there |

All of these map onto `SslClientAuthenticationOptions`. The same options object is used for control and data connections.

### Data connection TLS

- The FTP client is always the TLS client on the data connection, in both passive and active mode.
- **Session reuse is required for interoperability.** vsftpd (`require_ssl_reuse`), ProFTPD and FileZilla Server reject a data connection whose TLS session does not resume the control connection's session. The client must offer resumption on each data handshake, using the same `TargetHost` and client certificate as the control connection.
- Uploads end with `SslStream.ShutdownAsync()` (TLS `close_notify`) before the socket closes, so the server does not treat the file as truncated.
- Downloads accept end-of-stream without `close_notify` only when `AllowUncleanDataShutdown` is set (default `true` for compatibility). When the expected size is known, the byte count is always verified.

**Risk to verify first:** TLS session resumption behavior of `SslStream` differs by platform (SChannel on Windows, OpenSSL on Linux) and with TLS 1.3 tickets. Phase 3 begins with a spike test against vsftpd with `require_ssl_reuse=YES` on Windows and Linux. If resumption fails on a platform, record it in `docs/decisions.md` and stop for a decision before continuing.

### Clear Command Channel (CCC)

`CCC` (RFC 2228 §3, RFC 4217 §12.3) lets a NAT device read the control channel after login. It is opt-in through `ClearCommandChannelAfterLogin`. After a `200` reply, send `close_notify`, keep the underlying socket open (`leaveInnerStreamOpen: true`) and continue in plaintext. Data connections stay protected. This is scheduled for Phase 7.

## SFTP implementation

`SftpClient` never talks to an SSH library directly. It works through a provider interface, so developers can choose the native `ZoatFtp.Ssh` stack, the SSH.NET wrapper, or a provider they write themselves.

### SSH provider model (`ZoatFtp.Ssh.Abstractions`)

There are two plug-in levels because SSH libraries expose different things. SSH.NET keeps its SSH channel types internal and offers only a finished SFTP client, so it plugs in at the session level. A library that can open a raw subsystem channel plugs in at the connection level and reuses ZoatFtp’s own SFTP v3 to v6 codecs.

| Level | Interface | The provider supplies | Used by |
| --- | --- | --- | --- |
| Session | `ISftpSessionProvider` | SSH and SFTP | `ZoatFtp.Ssh.SshNet` |
| Connection | `ISshConnectionProvider` | SSH only | `ZoatFtp.Ssh` (native) |

`SftpClient` depends only on `ISftpSessionProvider`. `SubsystemSftpSessionProvider` in `ZoatFtp.Sftp` adapts any `ISshConnectionProvider` to it.

```csharp
namespace ZoatFtp.Ssh;

public interface ISftpSessionProvider
{
    string Name { get; }
    ValueTask<ISftpSession> ConnectAsync(SshConnectionOptions options, CancellationToken ct = default);
}

public interface ISftpSession : IAsyncDisposable
{
    bool IsConnected { get; }
    int ProtocolVersion { get; }             // negotiated SFTP version, 3 to 6
    string InitialDirectory { get; }
    SftpSessionFeatures Features { get; }   // flags: AtomicRename, Checksum, Fsync, ConcurrentOperations

    IAsyncEnumerable<RemoteItem> ListAsync(string path, CancellationToken ct = default);
    ValueTask<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default);   // does not follow links
    ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken ct = default);
    ValueTask<Stream> OpenWriteAsync(string path, WriteMode mode, long offset, CancellationToken ct = default);
    ValueTask DownloadAsync(string path, Stream destination, long offset, IProgress<long>? progress, CancellationToken ct = default);
    ValueTask UploadAsync(Stream source, string path, WriteMode mode, long offset, IProgress<long>? progress, CancellationToken ct = default);
    ValueTask DeleteFileAsync(string path, CancellationToken ct = default);
    ValueTask CreateDirectoryAsync(string path, CancellationToken ct = default);
    ValueTask DeleteDirectoryAsync(string path, CancellationToken ct = default);
    ValueTask RenameAsync(string from, string to, bool overwrite, CancellationToken ct = default);
    ValueTask SetModifiedTimeAsync(string path, DateTimeOffset time, CancellationToken ct = default);
    ValueTask CreateSymbolicLinkAsync(string linkPath, string targetPath, CancellationToken ct = default);
}

public interface ISshConnectionProvider
{
    string Name { get; }
    ValueTask<ISshConnection> ConnectAsync(SshConnectionOptions options, CancellationToken ct = default);
}

public interface ISshConnection : IAsyncDisposable
{
    ValueTask<ISshChannel> OpenSubsystemAsync(string name, CancellationToken ct = default);
}

public interface ISshChannel : IDuplexPipe, IAsyncDisposable;
```

`SshConnectionOptions` holds the host, port, user name, ordered credentials, `IHostKeyVerifier`, proxy, timeouts, keep-alive interval and algorithm policy. `SftpClient` builds it from `SftpClientOptions`.

**Choosing a provider**

```csharp
var native = new SftpClient(new NativeSshProvider(), options);
var sshNet = new SftpClient(new SshNetProvider(), options);

services.AddZoatFtp(b => b.UseSshProvider(new SshNetProvider()));
```

There is no hidden default. `FileTransferClient.Create` throws `InvalidOperationException` for an `sftp://` address when no provider was supplied, and the message names both packages. Never discover providers by reflection or assembly scanning, which would break Native AOT.

**Rules every provider must follow**

- Call `IHostKeyVerifier` on every connection and fail when it rejects the key. The verifier is synchronous, so any slow lookup happens before connecting.
- Apply the algorithm policy. SHA-1, CBC and other legacy algorithms stay off unless `AllowLegacyAlgorithms` is set.
- Translate library exceptions to the shared hierarchy, with the original as `InnerException`. No third-party type appears in a public signature outside the provider’s own options.
- Honor cancellation, and report unsupported features through `Features` rather than emulating them silently.
- Throw `NotSupportedException` at connect time when a configured credential type is not supported.
- Pass `SftpSessionProviderContractTests`, an abstract NUnit fixture in `ZoatFtp.TestKit`.

### SSH.NET provider (`ZoatFtp.Ssh.SshNet`)

`SshNetProvider` wraps `Renci.SshNet.SftpClient`. SSH.NET is MIT-licensed and marked AOT-compatible; pin the latest stable release (2026.0.1 in December 2026). `SshNetProviderOptions` has a `ConfigureConnection` callback for SSH.NET settings that ZoatFtp does not model, such as retry attempts. It runs before the host key handler is attached and the algorithm policy is applied, so it cannot weaken either.

| Area | SSH.NET behavior | What the wrapper does |
| --- | --- | --- |
| Host keys | `HostKeyEventArgs.CanTrust` starts as `true`, so an unhandled event accepts any key | Always attach a handler, set `CanTrust = false` first, then set it from the verifier’s answer |
| Algorithms | `ConnectionInfo` offers legacy algorithms | Remove every algorithm the policy disallows before connecting |
| Uploads | `SftpFileStream` waits for each buffer it writes; `UploadFileAsync` sends many requests at once | Use `UploadFileAsync` for whole-file uploads, and the stream only for resume, append and `OpenWriteAsync` |
| Rename with overwrite | `RenameFileAsync` has no POSIX option; the synchronous `RenameFile` does | Run the synchronous overload with `Task.Run` |
| Modified time, symlinks | Synchronous only | Run with `Task.Run` |
| Server extensions | The extension list is not public | Report only features the wrapper can confirm; leave `Checksum` and `Fsync` off |

`Task.Run` is allowed in this package only. A synchronous call that has started cannot be cancelled, so check the token first and document the limit on `SshNetProvider`.

Source: [SSH.NET repository](https://github.com/sshnet/SSH.NET), read December 22, 2026.

### Native provider (`ZoatFtp.Ssh`)

`NativeSshProvider` is ZoatFtp’s own SSH-2 stack in three layers: transport (RFC 4253), user authentication (RFC 4252, RFC 4256) and connection (RFC 4254). The SFTP codecs for versions 3 to 6 run on top of it. The sections below specify these layers, and the wire-level rules in them apply to the native provider only.

### SSH transport (`ZoatFtp.Ssh.Transport`)

**Version exchange** (RFC 4253 §4.2): send `SSH-2.0-ZoatFtp_<version>` + CRLF. Read lines until one starts with `SSH-2.0-` or `SSH-1.99-`; ignore earlier lines. Reject identification lines over 255 bytes and stop after 50 pre-banner lines.

**Binary packets** (RFC 4253 §6): `packet_length`, `padding_length`, payload, at least 4 bytes of random padding to the cipher block size, then the MAC. Accept packets up to 35,000 bytes and payloads up to 32,768 bytes. Sequence numbers are `uint32` and wrap.

**Algorithm negotiation** (RFC 4253 §7.1): the chosen algorithm is the first entry in the client's list that the server also lists. Handle `first_kex_packet_follows` by discarding a wrong guess. Offer these lists, in this order:

| Category | Offered by default | Opt-in (`AllowLegacyAlgorithms`) |
| --- | --- | --- |
| Key exchange | `mlkem768x25519-sha256`, `curve25519-sha256`, `curve25519-sha256@libssh.org`, `ecdh-sha2-nistp256`, `ecdh-sha2-nistp384`, `ecdh-sha2-nistp521`, `diffie-hellman-group-exchange-sha256`, `diffie-hellman-group16-sha512`, `diffie-hellman-group14-sha256`, plus markers `ext-info-c` and `kex-strict-c-v00@openssh.com` | `diffie-hellman-group14-sha1` |
| Host key | `ssh-ed25519`, `ecdsa-sha2-nistp256`, `ecdsa-sha2-nistp384`, `ecdsa-sha2-nistp521`, `rsa-sha2-512`, `rsa-sha2-256` | `ssh-rsa` (SHA-1) |
| Cipher | `chacha20-poly1305@openssh.com`, `aes256-gcm@openssh.com`, `aes128-gcm@openssh.com`, `aes256-ctr`, `aes192-ctr`, `aes128-ctr` | `aes256-cbc`, `aes128-cbc` |
| MAC (non-AEAD ciphers only) | `hmac-sha2-256-etm@openssh.com`, `hmac-sha2-512-etm@openssh.com`, `hmac-sha2-256`, `hmac-sha2-512` | `hmac-sha1` |
| Compression | `none` | — |

3DES, RC4, MD5 MACs and `diffie-hellman-group1-sha1` are never implemented.

**Post-quantum key exchange** (RFC 10042): `mlkem768x25519-sha256` combines ML-KEM-768 with X25519, so recorded traffic stays safe unless both are broken. It protects the session keys only; host keys and user keys stay classical.

- Client message `SSH_MSG_KEX_HYBRID_INIT` (30) carries `C_INIT`: the 1,184-byte ML-KEM public key, then the 32-byte X25519 public key.
- Server message `SSH_MSG_KEX_HYBRID_REPLY` (31) carries the host key, `S_REPLY` (the 1,088-byte ML-KEM ciphertext, then the 32-byte X25519 public key) and the signature. Check that `S_REPLY` is exactly 1,120 bytes before decapsulating.
- The shared secret is `K = SHA256(K_PQ || K_CL)`, ML-KEM part first. Encode `K` as an SSH `string` in the exchange hash and in key derivation, not as an `mpint` like every other method in this list.
- On any length or validity failure, disconnect with `SSH_DISCONNECT_KEY_EXCHANGE_FAILED`. Generate new ML-KEM and X25519 keys for every exchange, including rekeys, and zero the secrets afterward.
- Use the BCL `MLKem` type when `MLKem.IsSupported` is true: Linux with OpenSSL 3.5 or later, and Windows 11 or Windows Server 2025 with current updates. Otherwise, including on macOS with .NET 10, use BouncyCastle’s ML-KEM. The method is therefore offered on every platform.
- Expose the negotiated algorithms on the connection. Log a Warning when the key exchange is not post-quantum, as OpenSSH 10.1 and later do. `RequirePostQuantumKeyExchange` (default `false`) removes every classical method from the offer.
- The SSH.NET provider already supports this method. It must apply the same warning and the same option.

**Key derivation** (RFC 4253 §7.2): keys are `HASH(K || H || letter || session_id)`, extended as the RFC describes. The first exchange hash `H` becomes the session ID for the connection's lifetime.

**Strict key exchange** (OpenSSH PROTOCOL, CVE-2023-48795 "Terrapin"): when both sides offer the strict-KEX marker, reset sequence numbers after each `SSH_MSG_NEWKEYS`, and disconnect on any message other than KEX messages during the initial exchange.

**Host key verification** is mandatory. `SftpClientOptions.HostKeyVerifier` (`IHostKeyVerifier`) must be set or the constructor throws. The verifier receives the host, port, algorithm, public key blob and the `SHA256:<base64>` fingerprint, and returns accept or reject. Built-in verifiers:

- `KnownHostsVerifier`: reads OpenSSH `known_hosts`, including hashed `|1|` host entries and `@revoked`. `@cert-authority` is out of scope for v1.
- `FingerprintVerifier`: one or more pinned SHA-256 fingerprints.
- `AcceptAnyHostKeyVerifier`: tests only; logs a Warning on every connect.

**Rekeying**: start a new key exchange after 1 GiB in either direction or 1 hour, whichever comes first, and within RFC 4344 §3 block limits. Answer server-initiated rekeys at any time; pause outbound channel data during the exchange.

**Other messages**: ignore `SSH_MSG_IGNORE` and `SSH_MSG_DEBUG` (log at Trace), reply to unknown types with `SSH_MSG_UNIMPLEMENTED`, and map `SSH_MSG_DISCONNECT` to `SshDisconnectedException` carrying the reason code. Keep-alive sends `keepalive@openssh.com` as a global request every `KeepAliveInterval`.

### User authentication (`ZoatFtp.Ssh.Auth`)

- Request the `ssh-userauth` service, then try the methods in `SftpClientOptions.Authentication` in order. Track `partial success` for servers that need two factors.
- **publickey** (RFC 4252 §7): send the unsigned query first, then the signed request. For RSA keys choose `rsa-sha2-512` or `rsa-sha2-256` from `server-sig-algs` (RFC 8308 §3.1).
- **password** (RFC 4252 §8): a `SSH_MSG_USERAUTH_PASSWD_CHANGEREQ` raises `SshPasswordExpiredException` unless a change-password callback is supplied.
- **keyboard-interactive** (RFC 4256): prompts go to an `IKeyboardInteractiveHandler`. A convenience handler answers a single echo-off prompt with the configured password.
- `SSH_MSG_USERAUTH_BANNER` text is raised through a `Banner` event and logged at Information.
- Private key readers: OpenSSH `openssh-key-v1` (unencrypted, and encrypted with `bcrypt` KDF + `aes256-ctr`/`aes256-gcm@openssh.com`), PKCS#8 PEM (encrypted or not), PKCS#1 `RSA PRIVATE KEY` and SEC1 `EC PRIVATE KEY` through the BCL `ImportFromPem` APIs. `bcrypt_pbkdf` is implemented in-house on a Blowfish primitive and tested with OpenSSH's vectors.
- Out of scope for v1: SSH agent, OpenSSH certificates, PuTTY `.ppk` keys (see Decisions).

### Connection protocol (`ZoatFtp.Ssh.Connection`)

- Open one `session` channel with a 2 MiB initial window and 32,768-byte maximum packet. Send a `subsystem` request for `sftp` with `want_reply = true` (RFC 4254 §6.5).
- Respect the server's window: block sends when it reaches zero and resume on `SSH_MSG_CHANNEL_WINDOW_ADJUST`. Send a window adjust when more than half of the local window has been consumed.
- Log extended data (stderr) at Debug. Handle `EOF` and `CLOSE` in both directions; a closed channel faults the `SftpClient`.

### SFTP session (`ZoatFtp.Sftp`)

**Framing**: every packet is `uint32 length`, `byte type`, then `uint32 request-id` for all requests except `SSH_FXP_INIT`/`SSH_FXP_VERSION`. Send `INIT` with version 3. Parse extension name/value pairs from `VERSION` into `SftpExtensions`. Reject incoming packets larger than 256 KiB.

**Operation map**

| Operation | SFTP request | Notes |
| --- | --- | --- |
| Connect | `INIT`, then `REALPATH "."` | Initial working directory; the client tracks it, since v3 has no `CWD` |
| List | `OPENDIR`, repeated `READDIR` until `SSH_FX_EOF`, `CLOSE` | Stream entries through `IAsyncEnumerable` as each `NAME` arrives |
| Get item | `LSTAT` (or `STAT` when following links) |  |
| Read | `OPEN` (`READ`), pipelined `READ`, `CLOSE` | See pipelining |
| Write | `OPEN` (`WRITE \| CREAT` + `TRUNC` or `EXCL`), pipelined `WRITE`, optional `fsync@openssh.com`, `CLOSE` | Append and resume use `FSTAT` size + explicit offsets; OpenSSH ignores `SSH_FXF_APPEND` |
| Delete file / directory | `REMOVE` / `RMDIR` |  |
| Create directory | `MKDIR` |  |
| Rename | `posix-rename@openssh.com` when advertised, else `RENAME` | v3 `RENAME` fails if the target exists |
| Set modified time | `STAT` then `SETSTAT` with `ACMODTIME` | Keeps the existing access time |
| Symlink | `SYMLINK` | OpenSSH reverses the two path arguments relative to the draft; follow OpenSSH |
| Checksum | `check-file-handle` when advertised | Defined in filexfer-13 §9.1 |

**Status codes** (filexfer-02 §7): `SSH_FX_OK` 0, `EOF` 1, `NO_SUCH_FILE` 2, `PERMISSION_DENIED` 3, `FAILURE` 4, `BAD_MESSAGE` 5, `NO_CONNECTION` 6, `CONNECTION_LOST` 7, `OP_UNSUPPORTED` 8. Map 2 and 3 to the common exceptions in the cross-cutting section; others to `SftpStatusException` with code and message.

**Attributes** (filexfer-02 §5): flags for size, uid/gid, permissions, `ACMODTIME` and extended pairs. In v3, times are `uint32` Unix seconds, so values after 2106-02-07 cannot be represented; throw `ArgumentOutOfRangeException` for them.

**Pipelining**: keep up to `MaxOutstandingRequests` (default 64) `READ` or `WRITE` requests of `ChunkSize` (default 32 KiB) in flight. Match responses by request ID, as they may arrive out of order. A short `DATA` reply re-requests the remainder. If `limits@openssh.com` is advertised, cap chunk sizes at its `max-read-length` and `max-write-length`.

**Path encoding**: v3 does not define a character set. Send and receive UTF-8 by default; `SftpClientOptions.PathEncoding` overrides it.

### SFTP versions 4 to 6

The native provider supports SFTP versions 3, 4, 5 and 6. The SFTP session section above describes version 3, and this section lists what changes in later versions. No SFTP version became an RFC: version 4 is [draft 04](https://datatracker.ietf.org/doc/html/draft-ietf-secsh-filexfer-04), version 5 is [draft 05](https://datatracker.ietf.org/doc/html/draft-ietf-secsh-filexfer-05) and version 6 is [draft 13](https://datatracker.ietf.org/doc/html/draft-ietf-secsh-filexfer-13).

**Who supports what**

| Implementation | SFTP versions |
| --- | --- |
| `ZoatFtp.Ssh` (native) | 3, 4, 5, 6 |
| `ZoatFtp.Ssh.SshNet` | 3 only; SSH.NET sets its maximum version to 3 |
| OpenSSH server | 3 |
| [Bitvise SSH Server](https://bitvise.com/specifications) | 3, 4, 6 (not 5) |
| ProFTPD `mod_sftp` | 1 to 6 |
| [Apache MINA SSHD](https://apache.googlesource.com/mina-sshd/+/HEAD/docs/sftp.md) | 3 to 6 |

**Choosing a version**

- `SftpClientOptions` gets `MinProtocolVersion` (default 3) and `MaxProtocolVersion` (default 6).
- Send `INIT` with `MaxProtocolVersion`. The server answers with the lower of the two versions, so OpenSSH settles on 3.
- If the answer is above the maximum or below the minimum, disconnect with `SecurityNegotiationException` for a server below the minimum and `ProtocolViolationException` for one above the maximum.
- If the server settles on a version the caller has excluded, but its `versions` extension lists an allowed one, send `version-select` as the very first request (draft 13 §5.5). Otherwise never send it: a server must close the channel when it arrives late or names an unknown version.
- The SSH.NET provider throws `NotSupportedException` at connect time when `MinProtocolVersion` is above 3.
- Never retry silently at a lower version. A caller facing a broken server sets `MaxProtocolVersion` to 3.

**What changes on the wire**

| Area | v3 | v4 | v5 | v6 |
| --- | --- | --- | --- | --- |
| File names | No defined encoding | UTF-8 | UTF-8 | UTF-8, optional `filename-charset` |
| File type | Derived from permission bits | Type byte, always present | Same as v4 | Adds socket, device and FIFO types |
| Owner and group | Numeric IDs | Strings | Strings | Strings |
| Times | `uint32` seconds, access and modified together | 64-bit seconds, separate flags, optional nanoseconds, adds create time | Same as v4 | Adds attribute change time |
| `OPEN` | `pflags` | `pflags` | Access mask + disposition flags | Same as v5, more flags |
| `RENAME` | No flags | No flags | Overwrite, atomic, native | Same as v5 |
| `STAT` family | No flags | Requested-attributes hint | Same as v4 | Same as v4 |
| `NAME` entries | Include `longname` | No `longname` | No `longname` | Optional end-of-list flag |
| `DATA` | Data only | Data only | Data only | Optional end-of-file flag |
| Symlinks | `SYMLINK` | `SYMLINK` | `SYMLINK` | `LINK` with a symlink flag |
| Server limits | None in the draft | None | `supported` extension | `supported2` extension |
| Status codes | 0 to 8 | 0 to 13 | 0 to 17 | 0 to 31 |

**Attribute flags from version 4 on:** `SIZE` 0x1, `PERMISSIONS` 0x4, `ACCESSTIME` 0x8, `CREATETIME` 0x10, `MODIFYTIME` 0x20, `ACL` 0x40, `OWNERGROUP` 0x80, `SUBSECOND_TIMES` 0x100, `EXTENDED` 0x80000000. Version 5 adds `BITS` 0x200. Version 6 adds `ALLOCATION_SIZE` 0x400, `TEXT_HINT` 0x800, `MIME_TYPE` 0x1000, `LINK_COUNT` 0x2000, `UNTRANSLATED_NAME` 0x4000 and `CTIME` 0x8000. Draft 04 prints 0x40 for both `PERMISSIONS` and `ACL`; that is an error, and 0x4 is correct.

**Implementation rules**

- Use one codec class per version (`SftpV3Codec` to `SftpV6Codec`) behind an internal `ISftpCodec`, chosen once after `VERSION`. Do not scatter version checks through the request pipeline.
- Decode fields in the order the draft lists them, skip ACLs and unknown extended attributes by length, and reject nanosecond values above 999,999,999.
- For v5 and v6 `OPEN`, map reads to access mask `READ_DATA | READ_ATTRIBUTES` (0x81) with `OPEN_EXISTING` (2). Map writes to `WRITE_DATA | WRITE_ATTRIBUTES` (0x102) with `CREATE_NEW` (0), `CREATE_TRUNCATE` (1) or, for resume, `OPEN_EXISTING`. For append use `OPEN_OR_CREATE` (3) and explicit offsets.
- For rename with overwrite, v5 and v6 send `ATOMIC | OVERWRITE` (0x3). If the server returns `OP_UNSUPPORTED`, retry with `OVERWRITE` (0x1). v4 uses `posix-rename@openssh.com` when advertised, and otherwise deletes the target and renames, with `AtomicRename` off.
- Mask open flags and attributes with the server’s `supported` or `supported2` values, and cap reads at its `max-read-size` when that is not zero.
- Create links in v6 with `LINK`: new link path, existing path, then `true`. For `SYMLINK` in v3 to v5, reverse the arguments only when the server identifies itself as OpenSSH.
- Owner and group in `RemoteItem` are strings in every version; v3 numeric IDs are formatted as text.
- Map status 10 (`NO_SUCH_PATH`) to `RemoteNotFoundException` and 12 (`WRITE_PROTECT`) to `RemoteAccessDeniedException`. Leave the rest as `SftpStatusException` with the code.
- `PathEncoding` stays available in every version, because some v4+ servers do not send UTF-8.
- `check-file-handle` works in any version when advertised, and Bitvise offers it.

**Known server bugs** (from [WinSCP’s interoperability list](https://winscp.net/eng/docs/interoperability))

| Server | Bug | Handling |
| --- | --- | --- |
| Titan FTP | Malformed `supported2` in v6 | Ignore an extension that does not parse and log a Warning; if requests then fail, the caller sets `MaxProtocolVersion` to 4 |
| Cerberus FTP | Wrong end-of-list flag in v6 | Ignore the flag and read until `SSH_FX_EOF` |
| ProFTPD before 1.3.5a | Malformed `REALPATH` reply in v6 | Raise `ProtocolViolationException` naming the version cap as the workaround |
| VShell (Windows) | Sends `BITS` attributes in v4 | Accept `BITS` when decoding v4 |
| Foxit WAC | Not UTF-8 in v4+ | Caller sets `PathEncoding` |

## Cross-cutting concerns

All three clients share one exception hierarchy, one timeout model and one logging and telemetry scheme, so callers handle FTP and SFTP failures the same way.

### Exceptions

| Exception | Raised when | `IsTransient` |
| --- | --- | --- |
| `FileTransferException` (abstract base) | Any library failure; carries `Protocol`, `Host` | Per subclass |
| `RemoteUnavailableException` | FTP `550`/`450`; SFTP `NO_SUCH_FILE` (via subclass) | FTP `450` only |
| `RemoteNotFoundException` : `RemoteUnavailableException` | SFTP `NO_SUCH_FILE`; FTP only when `MLST`/`SIZE` confirms absence | No |
| `RemoteAccessDeniedException` | SFTP `PERMISSION_DENIED`; FTP `530`/`532` after login | No |
| `AuthenticationFailedException` | FTP `530` at login; all SSH auth methods exhausted | No |
| `SecurityNegotiationException` | TLS handshake or certificate failure, `AUTH TLS` refused, host key rejected, no common SSH algorithm | No |
| `ConnectionLostException` | Socket reset, FTP `421`, SSH disconnect, channel closed | Yes |
| `ProtocolViolationException` | Malformed reply or packet, size caps exceeded, MAC failure | No |
| `TransferIncompleteException` | Byte count differs from the known remote size | Yes |
| `FtpCommandException`, `SftpStatusException`, `SshDisconnectedException` | Protocol detail not covered above; carry reply code, status code or disconnect reason | Per code |

- `OperationCanceledException` from the caller's token is never wrapped.
- Timeouts surface as `TimeoutException`, never as `OperationCanceledException`, so callers can tell them apart.
- The library does not retry or reconnect on its own. `IsTransient` lets callers plug in Polly or `Microsoft.Extensions.Resilience`.
- After `ConnectionLostException` or a protocol violation, `State` becomes `Faulted` and every further call throws until `ConnectAsync` runs again.

### Timeouts

| Option | Default | Applies to |
| --- | --- | --- |
| `ConnectTimeout` | 15 s | TCP connect, proxy handshake, and TLS or SSH handshake together |
| `ResponseTimeout` | 30 s | Each FTP reply; each SSH/SFTP response |
| `DataConnectTimeout` | 15 s | Opening or accepting an FTP data connection |
| `TransferStallTimeout` | 60 s | No bytes moved on an open transfer |
| `AbortTimeout` | 10 s | Replies after `ABOR` |
| `DisconnectTimeout` | 2 s | Best-effort `QUIT` / `SSH_MSG_DISCONNECT` in `DisposeAsync` |

Implement each with a linked `CancellationTokenSource` and `CancelAfter`, translating its cancellation into `TimeoutException`.

### SOCKS5 proxy support

FTP, FTPS and SFTP can all run through a SOCKS5 proxy, set with one `Proxy` option on the shared options base. Every outbound TCP connection goes through a dialer, so protocol code never opens a socket itself.

```csharp
namespace ZoatFtp;

public interface IConnectionDialer
{
    ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default);
}

public sealed record Socks5ProxyOptions(string Host, int Port = 1080)
{
    public NetworkCredential? Credentials { get; init; }
    public ProxyDnsMode Dns { get; init; } = ProxyDnsMode.Remote;   // Remote or Local
}
```

`ZoatFtp.Abstractions` ships `TcpDialer` and `Socks5Dialer`. Another proxy type can be added later as another dialer.

**Handshake** (RFC 1928 §3–6, RFC 1929)

1. Open TCP to the proxy.
2. Offer method `0x00` (none), and `0x02` (username and password) only when credentials are set.
3. If the proxy picks `0x02`, send the RFC 1929 request. User name and password are UTF-8, 1 to 255 bytes each.
4. Send `CONNECT` with a domain name (`0x03`), IPv4 (`0x01`) or IPv6 (`0x04`) target.
5. Read the whole reply, including the bound address in any of the three forms, then hand over the stream. Never read past the reply, because the next bytes may be the server’s greeting.

**Name resolution**

- `Remote` (default) sends the host name to the proxy, so internal names resolve on the far side and no DNS query leaves the client.
- `Local` resolves the name once per session and sends that IP address for every connection.

**FTP data connections**

- Passive mode only. Active mode with a proxy fails options validation, since it would need `BIND`.
- Behind a proxy, the control socket’s peer is the proxy, not the server. For `EPSV` and `PASV`, open a second `CONNECT` to the same target used for the control connection, with the new port. Never use the socket’s remote address.
- When one host name maps to several servers, the proxy may resolve the data connection to a different one. `Local` mode avoids this by pinning the address.
- The address family of the server may be unknown with `Remote`, so `Auto` still tries `EPSV` first and may fall back to `PASV`.
- The data connection’s TLS handshake runs inside the tunnel, with the same `TargetHost` as the control connection.

**SFTP providers**

- Native: `NativeSshProvider` uses the dialer directly.
- SSH.NET: map the options to its own `ProxyTypes.Socks5` settings. Its SOCKS5 code encodes credentials as ASCII, so throw `NotSupportedException` for non-ASCII ones. It rejects a reply whose bound address is a domain name. For `Local` DNS, resolve the name first and pass the IP address.
- Host keys are always checked against the server’s own name, never the proxy’s.

**Errors and security**

- Failures raise `ProxyConnectionException` (a `FileTransferException`) carrying the proxy host and reply code. `IsTransient` is true for codes 1, 3, 4, 5 and 6, and false for 2, 7, 8 and rejected credentials.
- A failed proxy never falls back to a direct connection.
- SOCKS5 does not encrypt anything, and RFC 1929 sends the proxy password in clear text. Log a Warning when proxy credentials are used with a proxy that is not on a loopback address. Never log the credentials.
- TLS and SSH checks still protect FTPS and SFTP traffic from the proxy. Plain FTP exposes everything to it, so the existing plaintext warning still applies.
- Proxy settings come only from options. The library does not read `ALL_PROXY` or system proxy settings.

**Tests:** unit-test the handshake against a scripted fake proxy, covering each reply code, fragmented replies and a greeting that arrives in the same packet as the reply. Integration tests run Dante in a container, with and without credentials, on a network where the client can reach the servers only through the proxy.

### Logging and telemetry

- `ILogger` with `[LoggerMessage]` source-generated methods and stable event IDs per package (FTP 1000–1999, SSH 2000–2999, SFTP 3000–3999).
- Protocol traffic logs at Trace. `PASS` arguments, private keys, passphrases and keyboard-interactive answers are always redacted.
- `ActivitySource` named `ZoatFtp` with one activity per connect and per transfer; tags `zoatftp.protocol`, `server.address`, `zoatftp.bytes`.
- `Meter` named `ZoatFtp` with `zoatftp.bytes.sent`, `zoatftp.bytes.received`, `zoatftp.operation.duration` and `zoatftp.connections.active`. These flow to OpenTelemetry and Azure Monitor without extra code.

### Performance and memory

- Read control lines and SSH packets with `System.IO.Pipelines`; write wire formats with `BinaryPrimitives` over `Span<byte>`.
- Rent buffers from `ArrayPool<byte>.Shared`; zero buffers that held key material or decrypted payloads with `CryptographicOperations.ZeroMemory` before returning them.
- `ConfigureAwait(false)` on every await; no `.Result`, `.Wait()` or `Task.Run` wrappers.
- The native SFTP provider must reach at least 80% of OpenSSH `sftp` throughput for a 1 GiB file over loopback, for upload and for download. Measure a Release build against the same `sshd` with the same cipher, once with `aes256-gcm@openssh.com` and once with `chacha20-poly1305@openssh.com`. Compare the median of five runs after one warm-up, on one fixed machine rather than a shared CI runner. The SSH.NET provider is measured and recorded but has no target.

### AOT and trimming

- `IsAotCompatible` and `IsTrimmable` on every package; the AOT analyzers run as part of the build.
- No reflection, `dynamic` or runtime code generation.
- Options binding in the DI package uses the configuration binding source generator (`EnableConfigurationBindingGenerator`).

## Security requirements

The library fails closed: every insecure behavior below needs an explicit opt-in, and each opt-in logs a Warning on connect.

| # | Requirement | Source |
| --- | --- | --- |
| S1 | Plain FTP sends credentials in clear text. `FtpClient` with `Encryption = None` logs a Warning at connect unless `SuppressPlaintextWarning` is set. | RFC 2577 §7 |
| S2 | Explicit FTPS never falls back to plaintext when `AUTH TLS` is refused. | RFC 4217 §6 |
| S3 | TLS 1.2 is the floor; TLS 1.0, 1.1 and SSL 3 cannot be enabled. | RFC 8996 |
| S4 | Certificate chain and hostname validation are on by default; disabling them requires `AcceptAnyCertificate = true`. | RFC 9525 |
| S5 | SSH host keys must be verified through a configured `IHostKeyVerifier`; there is no default that accepts unknown keys. Every SSH provider must enforce this, including the SSH.NET wrapper. | RFC 4251 §4.1 |
| S6 | Strict KEX is offered on every connection. | CVE-2023-48795 |
| S7 | SHA-1 signatures, SHA-1 key exchange, CBC ciphers and `hmac-sha1` are off by default. | RFC 9142, RFC 8332 |
| S8 | Command arguments (paths, user names) containing CR or LF are rejected with `ArgumentException` before sending. | Command injection on the FTP control channel |
| S9 | PASV replies' IP addresses are ignored by default; active-mode data connections from any IP other than the control peer are refused. | RFC 2577 §3–4 |
| S10 | All length fields read from the network are bounds-checked before allocation: FTP reply caps, SSH packet ≤ 35,000 bytes, SFTP packet ≤ 256 KiB, string lengths ≤ remaining packet. | Denial of service |
| S11 | MAC and AEAD tag comparisons use `CryptographicOperations.FixedTimeEquals`. A MAC failure ends the connection with no detail sent to the peer. | RFC 4253 §6.4 |
| S12 | Secrets are never logged. Passwords may be passed as `string` or as a `Func<ValueTask<string>>` provider so callers can fetch them from Azure Key Vault on demand. | — |
| S13 | Local path helpers (`DownloadToFileAsync`) reject remote names containing `..`, `/`, `\` or drive letters when building local paths from listings. | Path traversal |
| S14 | Random padding, cookies and nonces come from `RandomNumberGenerator`. | RFC 4253 §6, §7.1 |

## Testing strategy

Every RFC requirement marked Required gets at least one unit test and one interoperability test against a real server, and `docs/conformance.md` maps RFC section → class → test.

### Conventions

- NUnit, Arrange / Act / Assert, one behavior per test, named `Method_Scenario_ExpectedResult`.
- Categories: `[Category("Unit")]` (default, no network), `[Category("Integration")]` (Docker required), `[Category("Interop")]` (algorithm and server matrix, nightly).
- No test sleeps; time-dependent code takes a `TimeProvider` and tests use `FakeTimeProvider`.

### Test layers

| Layer | What it covers | How |
| --- | --- | --- |
| Parser unit tests | Reply parser, FEAT, `227`/`229`/`257` parsing, MLSD facts, Unix and DOS `LIST` formats, SSH and SFTP packet codecs | Table-driven `[TestCaseSource]`; a corpus of real listings under `tests/Fixtures/listings/` |
| Crypto vector tests | X25519 (RFC 7748 §5.2), ML-KEM-768 (NIST ACVP vectors, run against both implementations), Ed25519 (RFC 8032 §7.1), AES-CTR (NIST SP 800-38A), AES-GCM, OpenSSH ChaCha20-Poly1305, `bcrypt_pbkdf`, key derivation | Published test vectors only |
| Scripted fake servers | FTP command flows, error codes, odd server behavior, aborts, timeouts | `ZoatFtp.TestKit` runs an in-process `TcpListener` that replays transcripts (`C: RETR a.txt` / `S: 150 …`) and fails on any unexpected command |
| SFTP logic tests | Pipelining, out-of-order responses, short reads, status mapping | Fake SFTP server over an in-memory duplex stream, bypassing SSH |
| Robustness tests | Truncated, oversized and random input to every parser | Randomized inputs must only ever raise `ProtocolViolationException` |
| Integration tests | End-to-end against real servers | Testcontainers with Dockerfiles built in-repo from Alpine packages |
| Interop matrix | Each SSH KEX, host key, cipher and MAC; each FTP data mode × TLS mode | Client options restrict the offered list to one algorithm per run |

### Integration servers

| Server | Modes tested | Notable configuration |
| --- | --- | --- |
| vsftpd | FTP, explicit FTPS, implicit FTPS | `require_ssl_reuse=YES`, `strict_ssl_read_eof=YES`, passive port range |
| ProFTPD (`mod_tls`) | FTP, explicit FTPS | MLSD, `HASH`-style checksums if available, `TLSOptions` session reuse |
| Pure-FTPd | FTP, explicit FTPS | `UTF8`, Unix listings |
| OpenSSH `sshd` (current release) | SFTP v3 | Password, publickey (Ed25519, ECDSA, RSA), keyboard-interactive; `limits@openssh.com` |
| ProFTPD (`mod_sftp`) | SFTP v3, v4, v5, v6 | One run per version, pinned with `SFTPClientMatch … sftpProtocolVersion` |
| Apache MINA SSHD | SFTP v3, v4, v5, v6 | Second, independent v4 to v6 implementation; small test server in a container |
| Bitvise SSH Server | SFTP v3, v4, v6 | Windows-only, run manually before a release; `check-file`, Windows file attributes |
| FileZilla Server, IIS FTP | FTP, FTPS | Windows-only, run manually before a release; DOS listing format |

GitHub Actions runs Unit on Linux and Windows, and Integration on Linux, for every pull request; the Interop matrix runs nightly on Linux. GitHub-hosted Windows runners cannot run Linux containers, so Integration on Windows runs on a Windows PC with Docker Desktop before each phase from Phase 1 is accepted. Line coverage target is 85% for `ZoatFtp.Ftp`, `ZoatFtp.Ssh` and `ZoatFtp.Sftp`.

## Build plan

The build runs in eight phases, each ending with acceptance criteria that must pass before Claude Code starts the next. FTP comes first because it validates the shared abstractions with the least cryptography.

1. **Phase 0: Scaffold and abstractions**
   - In github.com/sfager/ZoatFtp, create the repo layout, `Directory.Build.props`, central package management, `.editorconfig`, GitHub Actions workflow for Windows and Linux. Keep build, test and pack logic in dotnet commands or repo scripts, so a second CI system can call the same steps. Add the MIT license file and package license metadata.
   - Implement `ZoatFtp.Abstractions`: interface, models, options base, exception hierarchy, `RemotePath`.
   - Create `ZoatFtp.TestKit` with the transcript-replay fake FTP server.
   - *Accept when:* `dotnet build -warnaserror` and `dotnet test --filter Category=Unit` pass on both OSes; `PublicAPI.Unshipped.txt` lists the full abstraction surface; `RemotePath` tests pass.
2. **Phase 1: FTP control channel**
   - `FtpControlConnection`, `FtpReplyParser`, direct and SOCKS5 dialers, login sequence, `HOST`, `FEAT`, `OPTS UTF8`, `PWD`/`CWD`, `DELE`, `MKD`, `RMD`, `RNFR`/`RNTO`, `SIZE`, `MDTM`, `MFMT`, `NOOP`, `QUIT`.
   - *Accept when:* transcript tests cover every reply class (`1xx`–`5xx`), multi-line replies and `421` mid-session; integration tests log in and run every metadata command against vsftpd and Pure-FTPd, both directly and through SOCKS5.
3. **Phase 2: FTP data connections and transfers**
   - `EPSV`, `PASV`, `EPRT`, `PORT`; `RETR`, `STOR`, `APPE`; read and write streams; `REST` resume; `ABOR`; `MLSD`/`MLST`; Unix and DOS `LIST` parsers; `TYPE A`.
   - Write `FileTransferClientContractTests`, an abstract NUnit fixture of behavior every `IFileTransferClient` must satisfy; run it against FTP.
   - *Accept when:* a 1 GiB round trip matches by SHA-256 in every data mode, and in passive mode through SOCKS5; a download resumed after a killed connection matches; cancelling mid-transfer leaves the client usable; the listing corpus parses.
4. **Phase 3: FTPS**
   - Start with the TLS session reuse spike described in the FTPS section.
   - `AUTH TLS`, implicit mode, `PBSZ`/`PROT`, data channel TLS with `close_notify`, certificate options and pinning.
   - *Accept when:* the contract tests pass over explicit and implicit FTPS against vsftpd with `require_ssl_reuse=YES` on Windows and Linux; the contract tests also pass through SOCKS5; expired, self-signed and wrong-host certificates are rejected; a refused `AUTH TLS` raises `SecurityNegotiationException`.
5. **Phase 4: SSH provider model and SSH.NET provider**
   - `ZoatFtp.Ssh.Abstractions` with both plug-in levels, `KnownHostsVerifier` and `FingerprintVerifier`; `SftpClient` over `ISftpSessionProvider`; `SshNetProvider`; `SftpSessionProviderContractTests` and an in-memory fake provider in `ZoatFtp.TestKit`.
   - *Accept when:* the provider contract tests pass for the fake and SSH.NET providers; `FileTransferClientContractTests` pass for `SftpClient` with SSH.NET against OpenSSH; the same tests pass through SOCKS5; an unknown host key is rejected; a legacy-only server is refused by default; no SSH.NET type appears in the public API outside `ZoatFtp.Ssh.SshNet`.
6. **Phase 5: Native SSH-2 stack**
   - **5a, transport:** version exchange, packet codec, every key exchange, host key, cipher and MAC in the default list, strict KEX, rekeying. **5b, authentication and connection:** `none`, `password`, `publickey`, `keyboard-interactive`; private key readers including `bcrypt_pbkdf`; session channel with window flow control; `sftp` subsystem request through `ISshConnection`. Finish 5a before starting 5b.
   - *Accept 5a when:* all crypto vector tests pass; the interop matrix completes key exchange with OpenSSH for every algorithm; default options negotiate mlkem768x25519-sha256 with both the BCL and BouncyCastle ML-KEM; a session survives a server-forced rekey (`RekeyLimit 1M`). *Accept 5b when:* each auth method succeeds against OpenSSH; encrypted OpenSSH Ed25519, ECDSA and RSA keys load; a wrong passphrase raises a clear `ArgumentException`; a multi-factor `publickey,password` server config succeeds.
7. **Phase 6: SFTP v3 to v6 over the native stack**
   - **6a, version 3:** v3 codec with every operation in the SFTP operation map, pipelining and extension detection; `SubsystemSftpSessionProvider`; `NativeSshProvider`. **6b, versions 4 to 6:** version negotiation and `version-select`, the v4, v5 and v6 codecs, and the server bug handling. Finish 6a before starting 6b.
   - *Accept 6a when:* the same contract tests pass with the native provider and with SSH.NET, directly and through SOCKS5, with no test changed for either; out-of-order and short-read tests pass; a 100 MiB transfer survives a server-forced rekey; the native provider reaches 80% of OpenSSH throughput over loopback in both directions; 1 GiB benchmark results for both providers are recorded in `docs/benchmarks.md`. *Accept 6b when:* the contract tests pass at each of v4, v5 and v6 against ProFTPD and Apache MINA SSHD; OpenSSH still negotiates v3 with default options; a manual run against Bitvise passes at v3, v4 and v6; malformed-packet tests cover all four codecs.
8. **Phase 7: Hardening and packaging**
   - DI package and `FileTransferClientPool`, `CCC`, keep-alive during transfers, telemetry, Native AOT sample app, README and samples, NuGet metadata, Source Link, third-party notices, and the release workflow that publishes to GitHub Packages.
   - *Accept when:* the AOT sample publishes with zero trim or AOT warnings; all suites are green on both OSes; a separate sample app restores all seven packages from the private GitHub feed; `PublicAPI.Unshipped.txt` is moved to `Shipped`.

### After v1: Azure DevOps Pipelines side quest

Once Phase 7 is accepted, add an Azure DevOps pipeline to the same GitHub repo as a hands-on learning project. GitHub Actions stays the required check and the only release path. Claude Code must not start this work before v1 is complete, and should explain each step so Stephen can make the portal changes himself.

1. **Connect:** create an Azure DevOps organization and project, link the GitHub repo, and confirm the organization has Microsoft-hosted parallel jobs available.
2. **Build and test:** add `azure-pipelines.yml` with a Linux and Windows matrix for Unit and a Linux job for Integration. Publish test results and coverage.
3. **Restructure:** split the pipeline into build, test, pack and publish stages, and move shared steps into YAML templates under `.azuredevops/templates/`.
4. **Publish:** push prerelease packages to an Azure Artifacts feed, behind an environment with a manual approval.
5. **Secure:** read a test secret from Azure Key Vault through a service connection that uses workload identity federation, with no stored credentials.

*Accept when:* the same commit passes in both systems with matching test counts; an approved run publishes a prerelease package that a sample app restores from the feed; `docs/ci-comparison.md` records how the two systems differ.

## Decisions

Every decision below is settled. Claude Code should build to the Decision column, and ask before switching to an alternative.

| Topic | Decision | Alternatives | Needed by |
| --- | --- | --- | --- |
| Library and package name | `ZoatFtp` (decided) | Any name; also sets the root namespace and repo folder | Phase 0 |
| CI platform | GitHub Actions (decided) | Azure DevOps Pipelines, added as a second pipeline after v1 | Phase 0 |
| Distribution | Private NuGet packages on GitHub Packages, MIT license (decided) | nuget.org if the library goes public later; Azure Artifacts is used only in the post-v1 side quest | Phase 7 |
| SSH stack | Pluggable providers: our own SSH-2 stack plus an SSH.NET wrapper (decided) | Other SSH-2 libraries can be added later as separate provider packages | Phase 4 |
| Curve25519 / ChaCha20 source | `BouncyCastle.Cryptography` (managed, MIT-style license) (decided) | NSec (wraps native libsodium); an in-house implementation is not recommended | Phase 5 |
| SFTP versions | v3 to v6 in the native provider, v3 only through SSH.NET (decided) | Set MaxProtocolVersion to 3 by default if v6 proves unreliable in testing | Phase 6 |
| SSH agent, PuTTY `.ppk` keys, OpenSSH certificates | Out of scope for v1 (decided) | Add any of them after v1 if a partner needs one; agent support needs a Unix socket and the Windows `openssh-ssh-agent` named pipe | Phase 5 |
| Proxy support | SOCKS5 for all three protocols (decided) | HTTP `CONNECT` can be added later as another dialer | Phase 1 |
| Post-quantum key exchange | `mlkem768x25519-sha256` in v1, preferred by default (decided) | Add `sntrup761x25519-sha512` later for servers running OpenSSH 9.0 to 9.8 | Phase 5 |
| SFTP throughput target | 80% of OpenSSH `sftp` over loopback, native provider (decided) | Add a high-latency target later; loopback does not exercise one | Phase 6 |
