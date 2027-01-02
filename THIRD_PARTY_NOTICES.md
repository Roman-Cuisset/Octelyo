# Third-Party Notices

Octelyo is distributed under the **GNU General Public License v3.0** ([LICENSE](LICENSE)).
All third-party libraries used by Octelyo use permissive licenses compatible with GPL-3.0.

> **Original brand & UI assets:** The official vectorized Octelyo logo (`assets/branding/`), geometric UI icons (`src/Octelyo.App/Styles/Icons.axaml`), and native chart controls (`TrafficChartControl`, `SparklineControl`, `DonutSplitControl`) are original to Octelyo and distributed under **GPL-3.0**. No proprietary icons or fonts are redistributed.

| Component | Version | License | GPL-3.0 Compatibility | Purpose |
| --- | --- | --- | --- | --- |
| **OctetLedger.Core** (`Roman-Cuisset/octet-ledger`) | `v0.17.0` (`bb43e83`) | MIT | Compatible | Shared network counter engine, interface classification (`NetworkInterfaceClassifier`), and SQLite v7 store (Git submodule) |
| **Avalonia** / `Desktop` / `Themes.Fluent` / `Fonts.Inter` / `Headless.XUnit` | `12.2.2` | MIT | Compatible | Cross-platform desktop UI framework |
| **CommunityToolkit.Mvvm** | `8.4.2` | MIT | Compatible | MVVM infrastructure |
| **Microsoft.Data.Sqlite** (+ `Core`) | `10.0.16` | MIT | Compatible | SQLite access (via `OctetLedger.Core`) |
| **Microsoft.Diagnostics.Tracing.TraceEvent** | `3.2.6` | MIT | Compatible | ETW infrastructure dependency of OctetLedger.Core |
| **SQLitePCLRaw** (`bundle_e_sqlite3`, `core`, `lib.e_sqlite3`, `provider.e_sqlite3`) | `2.1.14` | Apache-2.0 | Compatible | Cross-platform native SQLite bindings |
| **SQLite** (native `e_sqlite3`) | Bundled via SQLitePCLRaw | Public Domain | Compatible | Local database engine |
| **Microsoft.NET.Test.Sdk** | `18.10.0` | MIT | Tests only | .NET test execution |
| **xUnit** / **xUnit v3** / `xunit.runner.visualstudio` | `2.9.3` / `3.2.2` / `4.0.0` | Apache-2.0 | Tests only | Automated test framework |
| **WiX Toolset** (`wix` CLI) | `6.0.2` | MS-RL / Apache-2.0 | Installer build only | Windows MSI installer generation (not redistributed inside the app) |

## MIT Notice — OctetLedger.Core

Copyright (c) 2026–2027 Roman Cuisset — Licensed under the MIT License (`deps/octet-ledger/LICENSE`).

> Legal note: `OctetLedger.Core`'s MIT license is unchanged. GPL-3.0 applies to Octelyo as a combined work, while all MIT and Apache-2.0 copyright notices of reused components are preserved in full.
