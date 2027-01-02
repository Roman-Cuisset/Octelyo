# Changelog

All notable changes to Octelyo are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and Semantic Versioning.

## [1.0.0-rc.4] — Windows qualification candidate

- Update the shared engine directly to OctetLedger.Core v0.17.0. The network history remains OLDG v7. Existing Octelyo application and budget stores keep their formats.
- Replace the Home refresh symbol with a two-arrow vector aligned with its label.
- Verify endurance from committed SQLite observations, including recorded zero traffic. Persist monitor state atomically and report interruptions and recoveries.
- Give RC4 a higher numeric Windows Installer version than RC1–RC3 to support in-place upgrades and reject downgrade through the older MSI packages.

## [1.0.0-rc.3] - 2026-12-30

### Changed / Integrated
- **Shared engine `OctetLedger.Core` v0.14.0** (`cdb803818c984640f0724449afc852d52142a2de`, MIT license): automatic transactional SQLite schema migration **v6 → v7** (`WITHOUT ROWID`, integer `adapter_key`, `minute_epoch`/`day_epoch`, RLE zero-span compaction via `traffic_zero_span`, verified `<db>.pre-v6-to-v7.bak` backup). On a test copy of a real database (`15.70 MiB`, 63,350 rows), RX/TX totals stayed bit-for-bit identical, 50,329 zero rows compacted into 1,250 spans, and an explicit `VACUUM` reduced file size to **`1.07 MiB` (-93.2%)**.
- **Removed duplicated SQL in `OctetLedgerEngineAdapter` & `TrafficStatisticsService`**: directly reuses indexed engine APIs (`ListInterfaces()`, `ReadBucketsRange()`, `GetFirstAvailableDateUtc()`, `GetStorageStatistics()`, `RunMaintenance()`).
- **Non-blocking daily maintenance (`Octelyo.Collector`)**: executes `store.RunMaintenance(checkpointWal: true, optimize: true)` daily after retention (no automatic `VACUUM`).
- **History importer compatibility (`OctetLedgerHistoryImporter`)**: full schema v7 support in source and destination while retaining legacy v1–v6 read support.
- **Startup IPC stall fix (`LocalIpcTransport`)**: fast Win32 `WaitNamedPipeW` probe (~120 ms max instead of 3,000 ms per attempt) when the collector is stopped, eliminating ~9 s startup delay.
- **Honest catch-up chart tooltips (`TrafficStatisticsService` / `TrafficChartControl`)**: flags catch-up buckets after prolonged gaps (`longest_interval_seconds > 3600` → `long_interval` notice without fabricating values) and removes misleading "missing data" tooltips on future hours.
- **Collector process resilience**: windowless Windows `WinExe` subsystem, job breakaway, headless logging, and clean restart behavior.

## [1.0.0-rc.2] - 2026-12-29

### Fixed / Optimized
- **Startup and UI responsiveness**: lazy-loaded secondary views (`StatisticsView`, `ApplicationsView`, `BudgetsView`, `SettingsView`), off-UI-thread SQLite queries with cancellation, adaptive polling (2 s Home / 5 s background), differential `OnPropertyChanged` notifications, and `PublishReadyToRun=true`.
- **Windows 11 title bar**: removed the gray DWM strip above the custom title bar (`ExtendClientAreaToDecorationsHint="True"`, `ExtendClientAreaTitleBarHeightHint="-1"`).
- **Build metadata**: aligned `InformationalVersion` with the clean Git commit hash.

## [1.0.0-rc.1] - 2026-12-24

### Changed / Fixed
- Fixed sidebar tagline wrapping, harmonized version strings across all 15 `.resx` catalogs, adjusted autostart checkbox to UI pre-selection only during onboarding, improved multi-database backup/restore consistency, and added endurance monitoring support.

## [0.9.0-beta.1] - 2026-12-24

### Changed / Integrated
- **Shared engine `OctetLedger.Core` v0.13.0** (`0670772ed9b70cbbe076fef65366a7efd21f3bc3`, MIT license): direct reuse of `NetworkInterfaceClassifier` for Unix/VPN/virtual adapters (`tailscale0`, `wg0`, `utun*`, `docker0`). Linux/macOS collectors remain marked planned until qualified.
- **Backups & restores (`OctelyoBackupService`)**: eliminated TOCTOU race between validation and extraction, added dedicated limits for `manifest.json` (64 KiB) and `settings.json` (1 MiB), actual decompressed-byte tracking, strict metadata validation, recovery journal (`in_progress` → `post_restore`), consent preservation, and manifest-based automatic backup rotation.
- **Budgets (`BudgetEvaluationService`)**: exact `Int128` threshold comparisons, daily archive boundary handling, and SQLite handle release during restore.
- **Native Windows notifications (`WindowsShellNotificationService`)**: distinct `Unknown` state on indeterminate `Shell_NotifyIconW` calls (preventing duplicate alerts), bounded STA semaphore, safe icon loading, and verified 64-bit `NOTIFYICONDATAW` ABI offsets.
- **Lightweight widget (`--widget`)**: single IPC call `get_widget_state`, Windows software rendering (no full D3D11/ANGLE GPU context for a 256×74 window), cached brushes/pens, and 400 ms position-save debounce.
- **Autostart (`AutoStartService`)**: optional collector-only launch via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` with no admin rights, requiring explicit consent and cleaned up on uninstall.
- **UI & i18n (15 languages)**: palette-aligned Fluent controls, explicit destructive buttons, widened sidebar (`248 px`), improved French pluralization and Russian wording.
- **Windows packaging & update foundation**: WiX 6.0.2 MSI and portable ZIP (`win-x64`, `win-arm64`), offline-tested `UpdateService` (disabled in pre-release builds; HTTPS + SHA-256 + ECDSA P-256 manifest support), and local WinGet draft manifests (`RomanCuisset.Octelyo`).

## [0.6.0-alpha] - 2026-12-24

### Consolidated
- **`BudgetEvaluationService`**: interval-algebra fix for `ComputeCoveredSeconds()`, saturating 128-bit sums, and conservative full-period forecasts that never trigger alerts on estimates alone.
- **`BudgetStore` (schema v2)**: strict DB identity checks, pre-migration verified backups, transactional notification outbox with bounded retries, and idempotent period renewals.
- **`WindowsShellNotificationService`**: pinned static `WndProc`, reference-counted window class registration, FNV-1a hashing, rune-safe truncation, and honest `AcceptedBySystem` vs `Displayed` tracking.

### Added
- **Portable WAL-safe backups (`OctelyoBackupService`)**: versioned ZIP archives with `manifest.json`, SHA-256 integrity checks, atomic writes, optional weekly auto-backup (keeps last 5 automatic archives without deleting manual backups).
- **Hardened restore**: symlink/path-traversal protection, size/entry caps, DB identity & integrity checks, free-space check, pre-restore safety archive, recovery journal, `adapter_state` sentinel reset, and stale notification expiration.
- **Retention, budget exports, selective deletion, and anonymized local diagnostics** with preview before export.
- **Complete 15-language catalog** (`fr-FR`, `en-US`, `ru`, `de`, `es`, `it`, `pt`, `pl`, `be`, `uk`, `nl`, `cs`, `zh-Hans`, `ja`, `tr`), **508 keys** per language, strict format parity, Unicode NFC normalization, and localized background notifications.

## [0.5.0-alpha] - 2026-12-24

### Added
- **Multi-instance network budgets** (`BudgetStore`, isolated `octelyo-budgets.db` schema v1): daily, weekly, or monthly limits (IEC or SI), global or per-interface scope, customizable thresholds (`50 / 80 / 100%` default), leap-year and DST handling.
- **Conservative local forecasts** and persistent threshold/renewal history.
- **Native OS notifications** via Windows `Shell_NotifyIconW` (`NIIF_RESPECT_QUIET_TIME`), dispatched by `octelyo-collector` even with the main window closed.
- **Independent floating desktop widget** (`--widget`), disabled by default, compact and graph modes, multi-monitor position memory, always-on-top, themes & palettes, reusing the single collector over IPC.

## [0.4.0-alpha] - 2026-12-24

### Consolidated
- **Windows ETW ABI verified against Windows SDK `10.0.26100.0`** (`evntrace.h`, `evntcons.h`): fixed `+8` byte callback offset, explicit calling convention, and automated ABI layout tests.
- **Lifecycle, PID reuse safety & two-phase persistence**: unexpected `ProcessTrace` exit detection, monotonic `TickCount64` cache, bounded memory caps, IPv4-mapped IPv6 loopback filtering, and two-phase batch drain/confirm/requeue.

### Added
- **Per-application monitoring *(optional, Windows ETW)***: driverless TCP/UDP IPv4/IPv6 tracing (`Microsoft-Windows-Kernel-Network`), stable hashed process identity, in-memory aggregator, isolated `octelyo-apps.db` store (30 d minute / 730 d daily retention), local icon extraction, VPN tunnel separation, IPC extensions, CSV/JSON exports, and full **Applications** view.
- **Importer & IPC hardening**: bidirectional overlap detection, WAL SHA-256 anti-mutation checks, pre-commit integrity checks, full client-task tracking, and idempotent shutdown.

## [0.3.0-alpha] - 2026-12-24

### Added
- Standalone background collector (`octelyo-collector`) with single-instance lock, bounded logging, automatic retention, and zero open TCP/UDP ports.
- Hardened Windows Named Pipe IPC (`PipeOptions.CurrentUserOnly`, explicit ACL denying `NetworkSid` and `AnonymousSid`, 256 KiB cap, command allowlist).
- Monotonic live rate service (`LiveTrafficRateService`), unified statistics service (`TrafficStatisticsService`, 10 periods), gap-aware charts (`TrafficChartControl`), formula-safe CSV and versioned JSON exports, safe read-only OctetLedger history importer, onboarding consent flow, manual interface selection mode, and IEC/SI/`bit/s` unit preferences.

## [0.2.0-alpha] - 2026-12-24

### Added
- Official vectorized branding (`assets/branding/`, **Premium** and **Minimal** variants, transparent alpha PNGs `16–1024 px`, ICO, tray, Linux/macOS icon sets).
- Centralized design system, WCAG 2.2 AA contrast tuning across 12 theme × palette combinations, native chart controls, custom title bar, collapsible sidebar, onboarding screen, and isolated in-memory demonstration mode.

## [0.1.0-alpha] - 2026-12-24

### Added
- Modular .NET 10 LTS solution (`Octelyo.slnx`) referencing `OctetLedger.Core` via Git submodule.
- Cross-platform contracts (`Octelyo.Abstractions`), engine adapter (`Octelyo.Engine`), VPN double-counting audit, 15-language localization framework (`Octelyo.Localization`), minimal collector, and initial Avalonia 12 MVVM desktop shell.
- Unit, headless UI, localization, and synthetic VPN test suites plus Windows x64/ARM64 GitHub Actions CI.
- GNU GPL v3.0 license (`LICENSE`).
