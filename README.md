<div align="center">

<br />

<img src="site/assets/symbol-premium.svg" width="84" height="84" alt="Octelyo official logo" />

# Octelyo

**Know where your bandwidth goes — 100% locally.**

A free, open-source, privacy-first desktop monitor for network traffic and Internet usage.

<br />

[![Version](https://img.shields.io/badge/version-1.0.0--rc.3%20(qualifying)-818CF8?style=flat-square&labelColor=0F172A)](https://octelyo.pages.dev/en/releases)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-14B8A6?style=flat-square&labelColor=0F172A)](LICENSE)
[![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%26%20macOS%20planned-14B8A6?style=flat-square&labelColor=0F172A)](#supported-platforms)
[![.NET 10](https://img.shields.io/badge/.NET-10-818CF8?style=flat-square&labelColor=0F172A)](global.json)
[![Avalonia 12](https://img.shields.io/badge/Avalonia-12.2-14B8A6?style=flat-square&labelColor=0F172A)](Directory.Build.props)
[![CI](https://img.shields.io/badge/CI-Windows%20x64%20%26%20ARM64-10B981?style=flat-square&labelColor=0F172A)](.github/workflows/ci.yml)

<br />

[Website](https://octelyo.pages.dev) &nbsp;·&nbsp;
[Features](https://octelyo.pages.dev/en/features) &nbsp;·&nbsp;
[Documentation](https://octelyo.pages.dev/en/documentation) &nbsp;·&nbsp;
[Download](https://octelyo.pages.dev/en/download) &nbsp;·&nbsp;
[Privacy](https://octelyo.pages.dev/en/privacy)

<br /><br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="site/assets/screen-home-dark.webp" />
  <source media="(prefers-color-scheme: light)" srcset="site/assets/screen-home-light.webp" />
  <img src="site/assets/screen-home-dark.webp" width="900" alt="Octelyo dashboard showing live download and upload speeds, daily usage, monthly total, traffic evolution chart, and download/upload split in demonstration mode" />
</picture>

</div>

<br />

## Overview

Most network monitoring tools require accounts, subscriptions, cloud dashboards, or intrusive drivers. **Octelyo** takes the opposite approach: it gives everyday users a clear, fast, and honest view of their Internet consumption while keeping every single byte of history on their own computer.

Built with **.NET 10**, **Avalonia UI**, and the shared **`OctetLedger.Core`** engine, Octelyo pairs a quiet background collector with a clean desktop interface — with **no account, no ads, no subscription, and no telemetry**.

> **Current candidate:** `v1.0.0-rc.4` — **Under active development — Final qualification in progress** (Windows x64 & ARM64). Linux and macOS are in preparation. Stable version `1.0.0` has not yet been released.

<br />

## Key Features

- **Real-time speeds** — Live download and upload rates computed with a monotonic clock, properly handling sleep cycles, wake-ups, and adapter counter resets.
- **Bandwidth & usage history** — Persistent local totals across days, weeks, months, and years, even after closing the main window.
- **Interactive statistics** — Explore 10 preset time ranges or custom date spans with area, line, and bar charts, mouse-wheel zoom, gap-aware lines (missing intervals are never fabricated), and CSV/JSON exports.
- **Per-application monitoring *(optional, Windows)*** — Uses native Windows ETW tracing (`Microsoft-Windows-Kernel-Network`) with no custom kernel driver. **Disabled by default**; requires Administrator rights or membership in the `Performance Log Users` group. Octelyo never modifies system permissions automatically.
- **Data budgets & alerts** — Create multiple daily, weekly, or monthly informational budgets with customizable thresholds (50 / 80 / 100% by default), conservative local forecasts, and native OS notifications dispatched even when the window is closed.
- **Floating desktop widget** — Optional, lightweight independent window in compact or graph mode with multi-monitor position memory and always-on-top toggle.
- **Smart network interfaces & VPN deduplication** — Automatic classification separates physical adapters from virtual and VPN tunnels (WireGuard, Tailscale, OpenVPN, loopback, bridges) to prevent double counting. Per-app mode also keeps VPN tunnel process traffic separate from application totals.
- **Quiet background collector** — Standalone `octelyo-collector` process communicates over ACL-restricted local IPC and opens zero TCP/UDP ports.
- **Backup, restore & exports** — WAL-safe portable ZIP backups with SHA-256 integrity checks, verified restore with pre-restore rollback backup, selective deletion, and formula-safe CSV / versioned JSON exports.
- **Customizable & accessible** — System, Light, and Dark themes; 4 independent WCAG AA accent palettes; collapsible sidebar; IEC (`GiB`), SI (`GB`), or `bit/s` units; and full keyboard navigation.

<br />

## Screenshots

<sub>All screenshots below show Octelyo <code>v1.0.0-rc.3</code> using isolated synthetic demonstration data — zero personal data.</sub>

<div align="center">

<table>
  <tr>
    <td width="50%" align="center">
      <img src="site/assets/screen-home-dark.webp" alt="Octelyo home dashboard in dark theme" /><br />
      <sub><b>Dashboard · Dark</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="site/assets/screen-home-light.webp" alt="Octelyo home dashboard in light theme" /><br />
      <sub><b>Dashboard · Light</b></sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="site/assets/screen-statistics-dark.webp" alt="Octelyo interactive statistics view" /><br />
      <sub><b>Statistics</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="site/assets/screen-applications-dark.webp" alt="Octelyo per-application breakdown view in demo mode" /><br />
      <sub><b>Applications (demo data)</b></sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="site/assets/screen-budgets-dark.webp" alt="Octelyo budgets view in dark theme" /><br />
      <sub><b>Budgets · Dark</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="site/assets/screen-settings-appearance-dark.webp" alt="Octelyo appearance settings with 3 themes and 4 palettes" /><br />
      <sub><b>Settings & Themes</b></sub>
    </td>
  </tr>
</table>

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="site/assets/screen-widget-graph-dark.webp" />
    <source media="(prefers-color-scheme: light)" srcset="site/assets/screen-widget-graph-light.webp" />
    <img src="site/assets/screen-widget-graph-dark.webp" width="296" alt="Octelyo floating desktop widget in graph mode" />
  </picture>
  &nbsp;&nbsp;&nbsp;&nbsp;
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="site/assets/screen-widget-compact-dark.webp" />
    <source media="(prefers-color-scheme: light)" srcset="site/assets/screen-widget-compact-light.webp" />
    <img src="site/assets/screen-widget-compact-dark.webp" width="256" alt="Octelyo floating desktop widget in compact mode" />
  </picture>
  <br />
  <sub><b>Independent Desktop Widget · Graph & Compact modes</b></sub>
</p>

</div>

<br />

## Privacy First

Octelyo is built to operate **100% locally**:

- **No account, no subscription, no ads, no cloud service, and no telemetry.**
- **No packet capture or browsing history** — only OS network counters and (when manually opted in) aggregated per-minute TCP/UDP byte totals per application are stored. No URLs, DNS queries, remote IP addresses, command-line arguments, or packet payloads are ever saved.
- **Explicit consent** — continuous collection does not start until you confirm it during onboarding.
- **Isolated local storage** — dedicated SQLite databases stored strictly inside your user profile (`%LOCALAPPDATA%\Octelyo` on Windows, `$XDG_DATA_HOME/Octelyo` on Linux, `~/Library/Application Support/Octelyo` on macOS). Octelyo never shares or modifies an active OctetLedger database.
- **Full data ownership** — export, back up, restore, or selectively delete your history at any time.

See [PRIVACY.md](PRIVACY.md) or the [public privacy policy](https://octelyo.pages.dev/en/privacy) for full details.

<br />

## Supported Platforms

| Platform | Architecture | Planned Formats | Status |
| --- | --- | --- | --- |
| **Windows 10 / 11** | x64, ARM64 | MSI (per-user), portable ZIP | **Final qualification (`1.0.0-rc.4`)** |
| **Linux** | x64, ARM64 | To be confirmed during qualification | In preparation |
| **macOS** | Apple Silicon, Intel | DMG, ZIP (planned) | In preparation |

**Current limitations:**
- **Windows per-app monitoring** is optional and off by default; it requires Administrator privileges or membership in `Performance Log Users`. Without elevated permissions, Octelyo clearly reports the limitation while global interface monitoring continues normally.
- **Linux and macOS** support is not yet available or qualified.
- **Code signing:** planned Windows releases will not carry a paid commercial Authenticode certificate, so SmartScreen may show a warning on first launch. Verify SHA-256 checksums once released and keep system protections enabled.

<br />

## Download and Installation

Stable version **1.0.0** is not yet published. Public download links are currently disabled and will be enabled automatically on the official website when Windows `1.0.0` is released.

Visit the official download page for current availability and release notes:

**[octelyo.pages.dev/en/download](https://octelyo.pages.dev/en/download)**

<br />

## Supported Languages

Octelyo includes complete, offline, Unicode NFC-normalized translations in **15 languages** (with English as automatic fallback and independent regional number/date formatting):

| | | | | |
| --- | --- | --- | --- | --- |
| English | Français | Deutsch | Español | Italiano |
| Português | Nederlands | Polski | Čeština | Türkçe |
| Русский | Українська | Беларуская | 简体中文 | 日本語 |

<br />

## Documentation

User guides, FAQs, and release history are available on the official website:

- [Documentation Center](https://octelyo.pages.dev/en/documentation)
- [Installation & First Run](https://octelyo.pages.dev/en/docs/getting-started)
- [Collector & Statistics](https://octelyo.pages.dev/en/docs/collector-and-stats)
- [VPN & Virtual Interfaces](https://octelyo.pages.dev/en/docs/vpn-interfaces)
- [Budgets & Desktop Widget](https://octelyo.pages.dev/en/docs/budgets-widget)
- [Backup, Restore & Uninstall](https://octelyo.pages.dev/en/docs/backup-restore)
- [FAQ & Support](https://octelyo.pages.dev/en/docs/faq-support)
- [Release History](https://octelyo.pages.dev/en/releases)

<br />

## Architecture

Octelyo is organized as a modular **.NET 10** solution with strict separation between data collection, storage, localization, and presentation:

| Component | Technology / Role |
| --- | --- |
| **`OctetLedger.Core`** *(submodule)* | Shared, auditable network counting and compact SQLite engine (`v0.17.0`, schema v7, MIT license) |
| **`Octelyo.Abstractions`** | Cross-platform contracts, domain models, and interfaces |
| **`Octelyo.Engine`** | Engine adapter, local IPC transport, ETW per-app collector, budgets, backups, exports, and notifications |
| **`Octelyo.Collector`** | Standalone background collector process with no UI dependency and zero open network ports |
| **`Octelyo.Localization`** | 15-language `.resx` resource catalog with CLDR plural rules and regional formatting |
| **`Octelyo.App`** | Desktop interface & floating widget built with **Avalonia UI 12.2.2** (MVVM, compiled bindings) |
| **Storage** | Isolated SQLite databases (`octelyo.db`, `octelyo-apps.db`, `octelyo-budgets.db`) with RLE zero-span compaction |

All builds are deterministic with `TreatWarningsAsErrors=true` and `NuGetAuditMode=all`. The official static website lives under [`site/`](site/) and builds with pure Node.js (zero npm dependencies).

<br />

## Build from Source

Prerequisites: **.NET 10 SDK** (matching [`global.json`](global.json)) and **Git** with submodule support.

```sh
git clone --recurse-submodules https://github.com/Roman-Cuisset/Octelyo.git
cd Octelyo
dotnet restore Octelyo.slnx
dotnet build Octelyo.slnx --configuration Release --no-restore
dotnet test Octelyo.slnx --configuration Release --no-build
dotnet run --project src/Octelyo.App/Octelyo.App.csproj
```

To smoke-test the standalone collector version output:

```sh
dotnet run --project src/Octelyo.Collector/Octelyo.Collector.csproj --configuration Release --no-build -- --version
```

To build the official static website locally (Node.js required):

```sh
node site/build.mjs
node --test site/localization.test.mjs
node site/preview.mjs
```

<br />

## Roadmap

- Complete final Windows `1.0.0` qualification and publish x64 & ARM64 MSI/ZIP releases.
- Publicly open the repository alongside the stable `1.0.0` release.
- Add native Linux support (x64 and ARM64).
- Add native macOS support (Apple Silicon and Intel).
- Continue improving accessibility, per-app monitoring coverage, and localization quality.

*(No delivery dates are promised; each platform will ship only after qualification.)*

<br />

## Contributing

Contributions, bug reports, and feature suggestions are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.

- Create a focused branch from `main`.
- Keep all visible UI text inside `Octelyo.Localization` and maintain compiled Avalonia bindings (`x:DataType`).
- Run `dotnet build Octelyo.slnx -c Release` and `dotnet test Octelyo.slnx -c Release` before submitting changes.
- Never commit secrets, personal databases, or compiled artifacts.
- Remove any personal information from logs or screenshots when reporting bugs.

<br />

## Security

Octelyo follows least-privilege design, strict local IPC ACLs, zero open network ports, formula-safe CSV exports, and atomic verified restores.

To report a security vulnerability responsibly, contact the maintainer directly without publishing exploits or personal network data. See [SECURITY.md](SECURITY.md) for details and supported versions.

<br />

## License

- **Octelyo** is free software licensed under the **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)**.
- The shared network engine **[`OctetLedger.Core`](https://github.com/Roman-Cuisset/octet-ledger)** is licensed under the **MIT License** (Copyright © 2026–2027 Roman Cuisset).
- Full third-party notices are available in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

<br />

## Related Projects

- **[MicCamWatch](https://miccamwatch.pages.dev)** — Local microphone and camera monitor with privacy controls for Windows, Linux, and macOS ([GitHub](https://github.com/Roman-Cuisset/miccamwatch)).
- **[OctetLedger](https://github.com/Roman-Cuisset/octet-ledger)** — Privacy-first CLI bandwidth monitor and shared `OctetLedger.Core` engine (MIT).
- **[Roman Cuisset](https://roman-cuisset.pages.dev)** — Developer website featuring free, local-first software projects.

<br />

<div align="center">
<sub>© 2026–2027 Roman Cuisset · Made for privacy and clarity.</sub>
</div>
