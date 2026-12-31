# Roadmap — Octelyo

> Milestones and future plans are directional and may evolve based on technical qualification results. No fixed delivery dates are promised.

## Current & Completed Stages

| Stage | Scope | Version | Status |
| --- | --- | --- | --- |
| **Foundation** | Modular .NET 10 / Avalonia 12 solution, shared `OctetLedger.Core` engine, VPN audit, 15-language framework | `0.1.0-alpha` | Completed (`f5775ed`) |
| **Visual Identity & UI Shell** | Official vector logo (Premium/Minimal), design system, 3 themes, 4 WCAG AA palettes, native chart controls, isolated demo mode | `0.2.0-alpha` | Completed (`434a819`) |
| **Continuous Collection & Stats** | Standalone background collector, ACL-hardened local IPC, persistent SQLite history, 10 periods, CSV/JSON exports, safe OctetLedger import | `0.3.0-alpha` | Completed |
| **Per-Application Monitoring** | Optional Windows ETW collector (TCP/UDP, IPv4/IPv6, driverless), VPN tunnel separation, isolated `octelyo-apps.db` | `0.4.0-alpha` | Implemented (elevated ETW qualification pending) |
| **Budgets, Notifications & Widget** | Multi-instance budgets, conservative forecasts, native Windows notifications, independent compact/graph widget | `0.5.0-alpha` | Completed |
| **Backups & Full Localization** | WAL-safe ZIP backups, verified restore with recovery journal, retention controls, anonymized diagnostics, all 15 complete languages | `0.6.0-alpha` | Completed |
| **Consolidation & Packaging** | `OctetLedger.Core v0.13.0`, hardened backups/notifications, lightweight software-rendered widget, collector autostart, MSI/ZIP packaging | `0.9.0-beta.1` | Completed |
| **Windows 1.0.0 Qualification** | `OctetLedger.Core v0.14.0` (schema v7 RLE compaction), startup speedup, IPC stall fix, endurance qualification, native ARM64 CI | `1.0.0-rc.3` | **In progress** |

## Planned Next Steps

- **Windows 1.0.0 Stable** — Complete final endurance and native ARM64 qualification, then publish official x64 & ARM64 MSI/ZIP releases with SHA-256 checksums and enable downloads on [octelyo.pages.dev](https://octelyo.pages.dev/en/download).
- **Linux Support (x64 & ARM64)** — Native Linux collector integration, system tray/notifications, desktop packaging, and hardware qualification.
- **macOS Support (Apple Silicon & Intel)** — Native macOS collector integration, packaging (`DMG` / `ZIP`), and hardware qualification.
- **Continuous Improvements** — Accessibility refinements, elevated Windows ETW qualification, clearer per-app onboarding guidance, and native-speaker localization reviews.

## Long-Term Distribution Targets

- **Windows:** Per-user MSI, portable ZIP, WinGet (`RomanCuisset.Octelyo`), and optional Microsoft Store / MSIX evaluation post-1.0.0.
- **Linux:** Formats to be confirmed during native qualification (`DEB`, `RPM`, `AppImage`, `TAR.GZ`, Flatpak evaluation).
- **macOS:** `DMG`, `ZIP`, and Homebrew Cask evaluation.

## Preliminary Resource Targets

These figures are **design targets**, not guaranteed benchmarks across every machine:

- **Collector alone:** ~20 MiB RAM target (40 MiB upper goal), ~0.1% average CPU (0.5% upper goal).
- **Desktop UI open:** ~100 MiB RAM target (180 MiB upper goal).
- **UI startup:** ~1 s target (2 s upper goal).
