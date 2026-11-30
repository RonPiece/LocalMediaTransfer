# Security Policy

## Supported versions

Security fixes are applied to the current default branch. Pre-release installer
builds and old test builds are not supported.

## Reporting a vulnerability

Use GitHub private vulnerability reporting or a private repository security
advisory when available. Do not publish authentication bypasses, path traversal,
arbitrary file-write issues, or remote execution details in a public issue.

Include the affected commit or version, reproduction steps, impact, and any
suggested mitigation. Acknowledgement and remediation timing depend on severity
and maintainer availability.

## Security model

- The server is intended for a trusted private LAN.
- Upload routes require a per-run token.
- Native Windows long-term credentials can request transfer approval but are
  rejected on upload routes. Each approved transfer receives an in-memory,
  exact-manifest grant and uses an exact receiver certificate pin.
- Installed iOS builds use pinned HTTPS. Windows creates a persistent per-user
  ECDSA certificate and the QR code binds its SHA-256 fingerprint during first
  trust. TLS 1.3 is preferred and TLS 1.2 remains available.
- Unencrypted HTTP is disabled by default. If the user explicitly enables the
  compatibility fallback on both platforms, anyone able to observe the local
  network may be able to observe traffic or authentication credentials.
- Do not port-forward the server, expose it directly to the Internet, or use it
  on an untrusted public Wi-Fi network.
- The installer firewall exceptions are program-scoped inbound TCP plus UDP
  discovery on port `45892`, Private profile only, and restricted to
  `LocalSubnet`.
- Nearby Windows discovery is separately opt-in, credential-free UDP unicast,
  private-IPv4-only, and bounded to 1,024 sender destinations per scan.
- The GUI stops only the server process it owns unless the user explicitly
  confirms conflict recovery.
- Normal GUI IPC authenticates the live session with the per-user control key
  and binds it to the exact GUI/server process identities and environment.
  Security commands are acknowledged and desired policy is replayed after a
  reconnect instead of being treated as successfully delivered on write.
- Windows first-pairing prompts display the same derived code concurrently on
  both computers. Sender and receiver confirmations may arrive in either order,
  but neither side alone creates trust.
- Denied and approved Windows pairing requests are terminal and do not retain an
  active pairing slot. Windows unpairing uses the saved credential over the
  pinned receiver connection to revoke receiver-side trust and active grants;
  local-only removal requires an explicit warning when remote revocation cannot
  be confirmed.
- The browser receives a random, upload-capable browser credential through an
  explicitly created five-minute, single-use fragment bootstrap. Creating a
  replacement invalidates the previous unused link. Successful exchange
  consumes the link, notifies the GUI, and creates a browser session that
  expires after 30 minutes without an authenticated request. The scoped
  credential is retained only in that origin's browser storage so refresh and
  reopening can resume; server restart, receiver-token rotation, expiry, or
  clearing site data ends it. Legacy query-token links are accepted only for
  compatibility and are scrubbed immediately.
- Receiver-wide history reads and deletion require the local Windows control pipe.
  Remote clients may submit summaries of their transfers.
- Each iPhone pairing uses a receiver-specific credential and Windows binds
  the approval dialog to an immutable, expiring request.
- Automatically allowing previously approved devices defaults off. Enabling it
  remains an explicit persisted choice.

## Secrets

Never commit real tokens, pairing codes, transfer grants, certificate
fingerprints, private keys, certificates, personal upload paths, or
captured user files. Test data must remain under
`%TEMP%\LocalMediaTransfer.Tests`.

Session tokens and browser connection links are copied without Windows
clipboard history or roaming. Diagnostic output passes through bounded secret
redaction, but logs and screenshots should still be treated as sensitive and
reviewed before sharing.

## Trust boundary

The per-user control key and current-logon named-pipe ACL protect against
accidental cross-process control and untrusted local sessions. They do not
protect against arbitrary malicious code already executing as the same Windows
user. Installer ACL and Authenticode policy are separate release-acceptance
controls and are not asserted by the developer build tests.

## Native dependency advisory review

The OpenSSL port is pinned to **3.6.4**, vcpkg commit
`7e43e0768a5af180a9cf75d87d692dce1b9da34f`, via an OpenSSL-only Git registry in
`vcpkg-configuration.json`. Other ports retain the manifest's existing builtin
baseline. CMake requires at least 3.6.4 so stale older installations fail the
configure gate. Dependency cache keys include both manifest and registry config.

The [upstream August 25 advisory](https://openssl-library.org/news/secadv/20260825.txt)
includes QUIC, CMS, CMP, raw-public-key and DTLS issues. The reviewed application
uses certificate-based TCP TLS, not these protocol/API paths; no reachable
exploit was established. Updating is patch maintenance, not evidence that each
advisory affects the application. Reassess if those APIs become dependencies.
The pinned port also retains the earlier Windows OpenSSL directory-layout fix.

Sources: [official vcpkg update](https://github.com/microsoft/vcpkg/commit/7e43e0768a5af180a9cf75d87d692dce1b9da34f),
[Microsoft registry configuration](https://learn.microsoft.com/en-us/vcpkg/reference/vcpkg-configuration-json).

This is a review of the pinned source baseline, not proof of an older distributed
installer's contents. Revalidate dependencies for every release.
