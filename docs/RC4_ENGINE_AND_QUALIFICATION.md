# RC4 engine and Windows qualification

RC4 references OctetLedger.Core v0.17.0 at `bb43e8318bf800553b7a3aa4e1aa332c7091b025`. The release tag includes documentation and a release workflow change beyond the functional source qualified at `2793c0105e79ceaa70db960543f24ca60a73bfdc`. Core is consumed through the pinned submodule and its MIT license ships with the Windows packages.

| Area | RC4 boundary |
| --- | --- |
| Interface counters and classification | Keep the existing Core adapter and the Octelyo profile. Preserve OLDG v7 and physical-interface accounting. |
| Application capture | Keep the existing opt-in ETW owner. A replacement needs native capture, session-conflict and historical compatibility checks. |
| Application history | Keep the Octelyo SQLite store. Core OLAP v1 is a separate format with additional coverage and source semantics. Any conversion needs an explicit adapter and must preserve the original. |
| Statistics | Continue using Core's indexed traffic queries. Keep existing Octelyo views and coverage semantics. A direct switch to Core analytics requires comparison on missing, zero and partial intervals and on archived time zones. |
| Budgets and forecasts | Keep Octelyo’s budget store, notification lifecycle and thresholds. Core budgets use an independent JSON format. Forecasts are outside RC4. |
| Maintenance and backup | Preserve Core’s OLDG maintenance and Octelyo’s coordinated multi-file profile backup and restore. |
| Services and locks | Keep Octelyo’s Windows lifecycle, IPC names and profile locks. |

## Endurance

Run `pwsh -NoProfile -File scripts/qualification/test-endurance-monitor.ps1` before starting an endurance run. The monitor requires PowerShell 7.5 or later and Python 3 with SQLite on the scheduled task account’s path.

Choose a fresh output directory and a distinct scheduled task name for each candidate. The following defaults assume a 60-second collector interval. Pass the actual collector cadence via `-CollectorIntervalSeconds` if different.

```powershell
pwsh -File scripts/qualification/start-endurance-monitor.ps1 -OutputDir artifacts/m8-d2/endurance -TargetEffectiveHours 24 -TaskName Octelyo-M8-RC4-Endurance -RegisterScheduledTask
pwsh -File scripts/qualification/endurance-status.ps1 -OutputDir artifacts/m8-d2/endurance -TaskName Octelyo-M8-RC4-Endurance -Summary
```

The status command checks the recorded process name, start time and heartbeat freshness. The text snapshot describes the last recorded sample. Missing SQLite access and collector observation states appear separately. Verified duration is based on committed observations, with each adjacent interval capped at the collector cadence. An interval crossing a monitor interruption is excluded. Old process-presence counters remain visible separately.

Record a daily maintenance pass, a controlled monitor interruption and separate periods with the GUI closed, open and the widget visible. The duration target alone does not validate these scenarios. Review alerts, collection continuity, integrity and resource measurements before signing off.

## Windows Installer

RC1–RC3 use numeric product version `1.0.0`. RC4 uses `1.0.1`. The numeric range up to `1.0.98` is reserved for subsequent 1.0.0 candidates and `1.0.99` for 1.0.0 stable. The build script allocates 100 numeric slots per subsequent SemVer patch. Test upgrades and downgrades with the exact Windows packages in isolated profiles. Direct execution of an older EXE remains subject to that binary’s own schema checks.
