# Mentions tierces — Third-Party Notices

Octelyo est distribué sous licence **GNU General Public License v3.0** ([LICENSE](LICENSE)).
Toutes les bibliothèques tierces utilisées en M1/M2 (`0.2.0-alpha`) utilisent des licences permissives compatibles avec la GPL-3.0. Aucune dépendance NuGet supplémentaire n'a été ajoutée en M2.

> **Ressources graphiques originales** : le logo officiel vectorisé (`assets/branding/`), les icônes géométriques d'interface (`src/Octelyo.App/Styles/Icons.axaml`) et les contrôles graphiques natifs (`TrafficChartControl`, `SparklineControl`, `DonutSplitControl`) sont propres à Octelyo et distribués sous **GPL-3.0**. Aucune icône ni police propriétaire n'est redistribuée.

| Composant | Version | Licence | Compatibilité GPL-3.0 | Usage |
|---|---|---|---|---|
| **OctetLedger.Core** (`Roman-Cuisset/octet-ledger`) | `v0.14.0` (`cdb8038`) | MIT | Compatible | Moteur partagé de collecte, classification (`NetworkInterfaceClassifier`) et stockage SQLite v7 (via sous-module Git) |
| **Avalonia** / `Desktop` / `Themes.Fluent` / `Fonts.Inter` / `Headless.XUnit` | `12.2.2` | MIT | Compatible | Framework graphique multiplateforme (open source) |
| **CommunityToolkit.Mvvm** | `8.4.2` | MIT | Compatible | Infrastructure MVVM |
| **Microsoft.Data.Sqlite** (+ `Core`) | `10.0.16` | MIT | Compatible | Accès SQLite (via `OctetLedger.Core`) |
| **SQLitePCLRaw** (`bundle_e_sqlite3`, `core`, `lib.e_sqlite3`, `provider.e_sqlite3`) | `2.1.14` | Apache-2.0 | Compatible | Liaison native SQLite multiplateforme |
| **SQLite** (moteur natif `e_sqlite3`) | Intégré via SQLitePCLRaw | Domaine public | Compatible | Base de données locale |
| **Microsoft.NET.Test.Sdk** | `18.10.0` | MIT | Tests uniquement | Exécution des tests .NET |
| **xUnit** / **xUnit v3** / `xunit.runner.visualstudio` | `2.9.3` / `3.2.2` / `4.0.0` | Apache-2.0 | Tests uniquement | Framework de tests automatisés |
| **WiX Toolset** (`wix` CLI) | `6.0.2` | MS-RL / Apache-2.0 | Build installateur uniquement | Génération des installateurs MSI Windows x64/ARM64 (non redistribué dans l'application) |

## Avis MIT — OctetLedger.Core

Copyright (c) 2026–2027 Roman Cuisset — Licensed under the MIT License (`deps/octet-ledger/LICENSE`).

> Note juridique : la licence MIT d'OctetLedger n'a **pas** été modifiée. La licence GPL-3.0 s'applique à l'œuvre Octelyo dans son ensemble ; les notices de copyright MIT/Apache-2.0 des composants réutilisés sont conservées intégralement.
