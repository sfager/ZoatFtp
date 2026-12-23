# Conformance map

Links each implemented standards requirement to the class that implements it and the tests that prove it. Every requirement marked Required in the guide needs at least one unit test and one test against a real server.

Add rows in the same change that implements the behavior. Do not add a row for planned work.

## FTP

| Standard and section | Requirement | Class | Unit test | Server test |
| --- | --- | --- | --- | --- |
| RFC 959 §4.2 | Single- and multi-line replies; inner lines starting with digits do not end a reply | `FtpReplyParser` | `FtpReplyParserTests` | `FtpControlChannelIntegrationTests` |
| RFC 959 §4.2 | Reply classes 1xx to 5xx | `FtpReply` | `FtpReplyParserTests.AddLine_SingleLineReply_ReturnsCodeAndClass` | `FtpControlChannelIntegrationTests` |
| RFC 959 §4.2, guide "Replies" | 1,000-line and 64 KiB reply caps | `FtpReplyParser`, `FtpControlConnection` | `FtpReplyParserTests`, `FtpControlConnectionTests` | n/a |
| RFC 959 §4.1.1 | `USER`, `PASS`, `ACCT` login sequence, 120 greeting, 421 | `FtpClient` | `FtpClientTests.ConnectAsync_*` | `FtpControlChannelIntegrationTests.ConnectAsync_*` |
| RFC 1123 §4.1.2.10 | 421 at any point closes the session | `FtpControlConnection` | `FtpControlConnectionTests.ReadReplyAsync_Reply421_*`, `FtpClientTests.DeleteFileAsync_Reply421MidSession_*` | n/a |
| RFC 854 | Strip Telnet IAC from replies; double 0xFF when sending | `FtpControlConnection` | `FtpControlConnectionTests` | n/a |
| RFC 2389 §3 | `FEAT` parsing | `FtpFeatureSet` | `FtpFeatureSetTests` | `FtpControlChannelIntegrationTests` |
| RFC 2640 §3, RFC 3659 §7.9 | `OPTS UTF8 ON`, `OPTS MLST` | `FtpClient` | `FtpClientTests.ConnectAsync_Utf8*` | `FtpControlChannelIntegrationTests` |
| RFC 7151 | `HOST` before `USER` | `FtpClient` | `FtpClientTests.ConnectAsync_SendHost*` | n/a |
| RFC 959 §4.1.3, Appendix II | `PWD`, `CWD`, `MKD`, `RMD`, `DELE`, `RNFR`/`RNTO`, `257` path unquoting | `FtpClient`, `FtpPathQuoting` | `FtpClientTests`, `FtpPathQuotingTests` | `FtpControlChannelIntegrationTests` |
| RFC 3659 §4, §5 | `SIZE`, `MDTM` | `FtpClient` | `FtpClientTests.GetFileSizeAsync_*`, `GetModifiedTimeAsync_*` | `FtpControlChannelIntegrationTests` |
| draft-somers-ftp-mfxx | `MFMT` | `FtpClient` | `FtpClientTests.SetModifiedTimeAsync_*` | `FtpControlChannelIntegrationTests` |
| RFC 959 §4.1.3 | `NOOP`, `QUIT`, keep-alive | `FtpClient` | `FtpClientTests.NoopAsync_*`, `DisconnectAsync_*`, `KeepAlive_*` | `FtpControlChannelIntegrationTests` |
| RFC 959 §3.2, §4.1.3 | `PASV`, `PORT`; passive connects before the transfer command, active accepts after `150` | `FtpClient` (`FtpClient.Data.cs`), `PassiveDataConnection`, `ActiveDataConnection` | `FtpClientDataTests.OpenReadAsync_Passive*`, `OpenReadAsync_Active*`; `FtpDataAddressTests` | `FtpDirectDataModeAcceptanceTests` |
| RFC 2428 §2, §3 | `EPSV` (any delimiter), `EPRT`, fallback to `PASV` on 500/502 remembered per session | `FtpClient`, `FtpDataAddress` | `FtpClientDataTests.OpenReadAsync_ExtendedPassive*`, `OpenReadAsync_EpsvUnimplemented_*`, `OpenReadAsync_ExtendedActive_*` | `FtpDirectDataModeAcceptanceTests`, `FtpProxiedDataModeAcceptanceTests` |
| RFC 2577 §3, guide S9 | PASV reply address ignored by default; active data peer must be the control peer or an allowed peer | `FtpClient`, `ActiveDataConnection` | `FtpClientDataTests.OpenReadAsync_PassiveReplyAddress_IsIgnoredByDefault`, `ActiveDataConnection_*` | `FtpDirectDataModeAcceptanceTests` (Active modes) |
| RFC 959 §4.1.3 | `RETR`, `STOR`, `APPE`, `ABOR`, final `226`/`250`, `426`/`451` surfaced | `FtpClient`, `TransferStream` | `FtpClientDataTests.OpenReadAsync_*`, `OpenWriteAsync_*`, `*Abor*`, `OpenReadAsync_CancelledWhileReading_*` | `FtpClientContractIntegrationTests` |
| RFC 959 §4.1.3, RFC 3659 §5.1 | `REST` with `REST STREAM` from `FEAT`; resume of downloads and uploads | `FtpClient` | `FtpClientDataTests.OpenReadAsync_Offset_*`, `OpenWriteAsync_Resume*`, `OpenWriteAsync_OverwriteWithOffset_*` | `FtpResumeAcceptanceTests` |
| RFC 959 §3.1.1.1, §4.1.2 | `TYPE A`/`TYPE I`; ASCII streams convert CRLF and the local newline; binary restored afterwards | `FtpClient`, `AsciiReadStream`, `AsciiWriteStream` | `FtpClientDataTests.OpenAscii*` | n/a |
| RFC 3659 §7 | `MLST`, `MLSD`, facts parsed case-insensitively, `cdir`/`pdir` skipped | `FtpClient`, `MlsxParser` | `ListParserTests.Mlsx*`, `FtpClientDataTests.ListAsync_Mlsd*`, `GetItemAsync_Mlst*` | `FtpClientContractIntegrationTests` (`GetItemAsync_*`, `ListAsync_*`) |
| RFC 959 §4.1.3 (de facto formats) | `LIST` parsers for Unix and DOS formats, custom parsers first, unparseable lines kept as `Other` with `RawListing` | `UnixListParser`, `DosListParser` | `ListParserTests`, `ListingCorpusTests` | `FtpClientContractIntegrationTests` |
| Guide S10 | Listing lines capped at 64 KiB; recursive delete depth cap and entry-name checks | `ListingLineReader`, `FtpClient` | `FtpClientDataTests.ListAsync_LineLongerThan64KiB_*`, `DeleteDirectoryAsync_*` | n/a |
| RFC 2577 §7 | Plain-text warning (S1) | `FtpClient` | `FtpClientTests.ConnectAsync_PlainFtp*` | n/a |
| Guide S8 | CR or LF in arguments rejected before sending | `FtpControlConnection` | `FtpControlConnectionTests.SendCommandAsync_CommandWithLineBreak_*` | n/a |

## FTPS

| Standard and section | Requirement | Class | Unit test | Server test |
| --- | --- | --- | --- | --- |

## SSH

| Standard and section | Requirement | Class | Unit test | Server test |
| --- | --- | --- | --- | --- |

## SFTP

| Standard and section | Requirement | Class | Unit test | Server test |
| --- | --- | --- | --- | --- |

## SOCKS5

| Standard and section | Requirement | Class | Unit test | Server test |
| --- | --- | --- | --- | --- |
| RFC 1928 §3 to §6 | Method negotiation, `CONNECT`, domain, IPv4 and IPv6 targets, full reply read | `Socks5Dialer` | `Socks5DialerTests.ConnectAsync_*` | `FtpControlChannelIntegrationTests` with a Dante proxy |
| RFC 1929 | Username and password sub-negotiation | `Socks5Dialer` | `Socks5DialerTests.ConnectAsync_WithCredentials_*` | n/a (Dante runs without auth) |
