# Contributing to Octelyo

Octelyo is an independent open-source project, and I would be genuinely happy to welcome anyone interested in helping it grow. Whether you are a developer, translator, designer, tester, or simply a user with ideas and feedback, your contribution is welcome. Even small improvements can make a meaningful difference. Feel free to open an issue, suggest an improvement, or submit a pull request. Thank you for your interest in Octelyo!

If you are new to open source, you are very welcome here too. Small pull requests — fixing a typo, improving a translation, clarifying documentation, or reporting a reproducible bug — are great ways to get started. If you are unsure how to approach a change, open an issue first and we can figure it out together.

## Ways to Contribute

- **Code contributions** — Fix bugs, refine existing features, or implement scoped improvements across the .NET solution.
- **Bug reports** — Open a [GitHub Issue](https://github.com/Roman-Cuisset/Octelyo/issues) with your Octelyo version, OS edition and architecture, expected vs. actual behavior, and steps to reproduce. Always remove personal data from logs or screenshots before posting.
- **Feature suggestions** — Share ideas or usability pain points in GitHub Issues, explaining the problem you want to solve.
- **Testing across platforms & hardware** — Test Octelyo on different Windows 10/11 editions, x64 and ARM64 devices, multi-monitor setups, VPN configurations (WireGuard, Tailscale, OpenVPN), and assistive technologies.
- **Linux & macOS development** — Native Linux and macOS support is planned. Research, platform integration feedback, and design discussions are welcome before implementation begins.
- **Translations & localization** — Octelyo ships in 15 offline languages aligned on Unicode NFC. Corrections, natural phrasing improvements, and native-speaker reviews are always appreciated.
- **UI/UX improvements** — Help refine clarity, visual hierarchy, keyboard navigation, screen-reader accessibility, and light/dark theme contrast.
- **Documentation** — Improve guides, FAQs, inline examples, or the official static website under [`site/`](site/).
- **Performance & security improvements** — Profile startup time, memory usage, SQLite queries, or review IPC/backup/export hardening.

> **Security notice:** Please do **not** report security vulnerabilities in public issues. Follow [SECURITY.md](SECURITY.md) instead.

## Technical Prerequisites

- **.NET 10 SDK** (matching [`global.json`](global.json)).
- **Git** with submodule support.
- **Node.js** *(optional)* — only required to build or test the static website under `site/` (zero npm dependencies).

## Getting Started & Build Commands

```sh
git clone --recurse-submodules https://github.com/Roman-Cuisset/Octelyo.git
cd Octelyo
dotnet restore Octelyo.slnx
dotnet build Octelyo.slnx --configuration Release --no-restore
dotnet test Octelyo.slnx --configuration Release --no-build
dotnet run --project src/Octelyo.App/Octelyo.App.csproj
```

To verify the standalone collector CLI output:

```sh
dotnet run --project src/Octelyo.Collector/Octelyo.Collector.csproj --configuration Release --no-build -- --version
```

To build and test the official website:

```sh
node site/build.mjs
node --test site/localization.test.mjs
node site/preview.mjs
```

## Development Workflow & Conventions

1. **Create a focused branch** from `main` (keep each pull request limited to a single concern).
2. **Code style & quality** — Follow `.editorconfig`. Builds enforce `Deterministic=true`, `TreatWarningsAsErrors=true`, and `NuGetAuditMode=all`.
3. **Avalonia 12 compiled bindings** — Compiled bindings are enabled by default; always declare `x:DataType` on views and `DataTemplate`s.
4. **Localization** — Never hardcode user-visible strings in `Octelyo.App`. Add keys to `Octelyo.Localization` (keeping English as the fallback and normalizing all strings to Unicode NFC).
5. **Shared engine boundary** — Do **not** modify `deps/octet-ledger` directly inside Octelyo. Changes to `OctetLedger.Core` belong in [`Roman-Cuisset/octet-ledger`](https://github.com/Roman-Cuisset/octet-ledger) and are integrated via a controlled submodule update.
6. **Data isolation** — Never share an active SQLite database between Octelyo and OctetLedger, and never invoke the `octetledger.exe` CLI from Octelyo.
7. **Privacy & hygiene** — Never commit secrets, API tokens, certificates, personal `.db` files, logs, or compiled artifacts. Keep the app free of telemetry, ads, cloud dependencies, and custom kernel drivers.
8. **Honesty in changes** — Clearly distinguish what was compiled, tested with simulated data, tested on real hardware, or left as planned work.

## License of Contributions

By submitting a contribution to Octelyo, you agree that your contribution will be licensed under the **GNU General Public License v3.0** ([LICENSE](LICENSE)). Changes contributed upstream to `OctetLedger.Core` remain under the **MIT License**.
