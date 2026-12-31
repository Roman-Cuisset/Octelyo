# Security Policy

## Supported Versions

Octelyo is currently under active development and final Windows qualification. Stable version `1.0.0` has not yet been released.

| Version | Supported | Notes |
| --- | --- | --- |
| `1.0.0-rc.3` (`main`) | Yes | Current development / release candidate |
| Older pre-releases | No | Please update to the latest code on `main` |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues, pull requests, or discussions.**

To report a vulnerability privately:

1. **Preferred:** Use GitHub **Private Vulnerability Reporting** on the repository's **Security** tab ([Report a vulnerability](https://github.com/Roman-Cuisset/Octelyo/security/advisories/new)).
2. **Alternative:** Contact the maintainer directly by email at `rcuisset69@gmail.com`.

When submitting a report, please include as much helpful detail as possible while **omitting personal network data**:

- Octelyo version or commit hash.
- Operating system edition and architecture.
- Affected component (for example: collector IPC, backup/restore, exports, ETW per-app collector, or installer).
- Clear steps to reproduce or a minimal proof of concept.
- Potential impact assessment.

Because Octelyo is maintained independently, no strict SLA or guaranteed response/fix timeframe can be promised. However, every valid report will be reviewed as promptly as possible, and remediation details will be coordinated before public disclosure.

## Responsible Disclosure

- Give the maintainer a reasonable opportunity to investigate and address the issue before publishing details or exploits.
- Do not access, alter, or disclose other users' data.
- Keep reports strictly focused on verifying and reproducing the vulnerability.

## Security and Privacy Principles

- **Least privilege** — Standard interface monitoring runs without administrator rights and without any custom kernel driver. Optional per-application monitoring on Windows (ETW `Microsoft-Windows-Kernel-Network`) is disabled by default; when enabled without Administrator rights or membership in `Performance Log Users`, Octelyo fails safely without modifying system groups or security policies.
- **No telemetry or data transmission** — Octelyo collects no analytics, telemetry, advertising identifiers, or automatic crash reports. Collected network history, application totals, budgets, and preferences remain strictly local and are never sent to any external server.
- **Optional update checks (separate from collected data)** — Octelyo includes a designed update-check mechanism (`UpdateService`) that is strictly opt-in, disabled in current pre-release builds, and never sends user traffic history. When enabled in future public builds, it will make only explicit HTTPS requests to GitHub (`github.com` / `objects.githubusercontent.com`) with mandatory SHA-256 and size verification, optional ECDSA P-256 manifest signatures, and no automatic installation.
- **Local storage isolation** — SQLite databases, settings, logs, and lock files remain confined to the user's Octelyo data directory (`%LOCALAPPDATA%\Octelyo` on Windows, `$XDG_DATA_HOME/Octelyo` on Linux, `~/Library/Application Support/Octelyo` on macOS). Active OctetLedger databases are never opened or modified automatically.
- **Hardened local IPC** — The standalone collector (`octelyo-collector`) listens on zero TCP/UDP network ports. On Windows, it communicates exclusively via a Named Pipe hashed to the user's data directory with an explicit ACL permitting only the current user SID (explicitly denying `NetworkSid` and `AnonymousSid`), `PipeOptions.CurrentUserOnly`, a 256 KiB message cap, strict JSON validation, protocol versioning, connection limits, and a strict command allowlist. On Unix platforms, it uses a domain socket inside a `0700` user directory (`0600` socket).
- **Safe exports, backups, and restores** — CSV exports neutralize spreadsheet formula prefixes (`=`, `+`, `-`, `@`, `\t`, `\r`, `\n`). Portable ZIP backups use SQLite online WAL-safe snapshots and atomic writes. Restore validates format version, product identity, entry count/size limits, path traversal/symlink protection, SHA-256 digests, and SQLite integrity checks before creating a pre-restore safety backup. Corrupted databases are never deleted automatically.
- **Reproducible builds & supply chain** — Builds enforce `Deterministic=true`, `ContinuousIntegrationBuild=true` in CI, `TreatWarningsAsErrors=true`, and `NuGetAuditMode=all`. CI workflows run with read-only `contents: read` permissions and zero embedded secrets.

## Known Limitations

- **Unsigned pre-release binaries** — Planned Windows releases do not carry a paid commercial Authenticode certificate. Windows SmartScreen or Smart App Control may display warnings on first launch. Always verify published SHA-256 checksums once available, and never disable operating-system protections.
- **SHA-256 backup checksums** — Backup manifest hashes verify file integrity against corruption, not cryptographic authenticity.
- **Cross-platform qualification** — Native Linux and macOS collectors, packaging, and Unix socket peer-credential checks (`SO_PEERCRED` / `LOCAL_PEERCRED`) have not yet been natively qualified.
- **Windows per-app ETW attribution** — Per-app byte totals require elevated privileges or `Performance Log Users`, exclude retransmissions/loopback, and cannot reconstruct processes that terminate before lookup.
