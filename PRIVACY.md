# Privacy Policy — Octelyo

**Octelyo** is designed to operate **100% locally**, with no external data collection, no account, and no cloud dependency.

## Data Collected Locally

- **Network interface counters** (via `OctetLedger.Core`): adapter ID, name, driver description, interface type, UTC timestamp, and bytes received/sent (counter deltas).
- **Per-application monitoring *(optional, disabled by default)***: hashed stable process identity, display name, executable name (plus local path solely to extract the app icon without network calls), local publisher, category, direction, protocol (`TCP`/`UDP`), and per-minute aggregated byte totals. No command-line arguments, URLs, DNS queries, remote IP addresses (loopback checks run ephemerally in memory only), or packet payloads are ever stored.
- **Preferences**: language, regional format, theme, accent palette, units, budgets, retention rules, and display preferences stored locally in `settings.json`.

## No Transmission of Personal Data

- No telemetry or analytics.
- No advertisements.
- No user accounts or sign-up.
- No subscriptions.
- No cloud service dependency.
- **Optional update checks (separate from collected data):** When enabled in future public builds, update checking will perform a distinct, opt-in HTTPS request to GitHub without sending any usage history. In current `1.0.0-rc.3` builds, update checks remain explicitly disabled.

## Where Data Is Stored

- **Windows:** `%LOCALAPPDATA%\Octelyo`
- **Linux:** `$XDG_DATA_HOME/Octelyo` (fallback: `~/.local/share/Octelyo`)
- **macOS:** `~/Library/Application Support/Octelyo`

Octelyo never automatically opens or modifies `%LOCALAPPDATA%\OctetLedger\octetledger.db`. Optional history import reads only a user-selected copy/fixture in read-only mode.

## Consent & Data Control

No continuous collection begins before explicit user confirmation during onboarding. Disabling collection stops the background collector while preserving existing history. You can export, back up, restore, or selectively delete any stored data at any time from **Settings → Data**.

## Contact

For privacy questions, contact `rcuisset69@gmail.com` or visit the [official privacy page](https://octelyo.pages.dev/en/privacy).
