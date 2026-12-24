# Architecture — Octelyo

## Vue d'ensemble

Octelyo et OctetLedger sont **deux produits autonomes** partageant un moteur commun versionné (`OctetLedger.Core`), hébergé dans `Roman-Cuisset/octet-ledger` et référencé en lecture seule par sous-module Git verrouillé sur un commit exact (`v0.13.0` / `0670772ed9b70cbbe076fef65366a7efd21f3bc3`).

```mermaid
flowchart TD
    Core["deps/octet-ledger: OctetLedger.Core (MIT, v0.13.0)"]
    Abs["Octelyo.Abstractions"]
    Eng["Octelyo.Engine"]
    Loc["Octelyo.Localization (15 langues, repli en-US)"]
    Col["Octelyo.Collector (worker autonome, sans GUI)"]
    App["Octelyo.App (Avalonia 12 MVVM)"]

    Eng --> Abs
    Eng --> Core
    Col --> Abs
    Col --> Eng
    App --> Abs
    App --> Eng
    App --> Loc
```

## Projets et responsabilités

| Projet | Rôle | Dépendances notables |
|---|---|---|
| `OctetLedger.Core` (sous-module) | Lecture compteurs OS, filtrage physique/virtuel, débits, SQLite (`TrafficStore`, schéma v6), sauvegardes/restauration, rétention, rapports | `Microsoft.Data.Sqlite` 10.0.16 |
| `Octelyo.Abstractions` | Contrats multiplateformes (`INetworkMonitor`, `ITrafficHistoryStore`, `IPlatformPaths`, `ICollectorControl`, `ISettingsStore`, `IIpcTransport`), modèles | Aucune |
| `Octelyo.Engine` | Adaptateur fin sur `OctetLedger.Core`, `LiveTrafficRateService` (horloge monotone), `LocalIpcServer`/`LocalIpcClient` durcis, `TrafficStatisticsService`, `TrafficExportService` (CSV/JSON), `OctetLedgerHistoryImporter`, `ProcessIdentityResolver`, `AppTrafficAggregator`, `WindowsEtwAppTrafficCollector`, `AppTrafficHistoryStore` (`octelyo-apps.db`), `CollectorProcessManager`, chemins isolés par OS, `settings.json` atomique | `Octelyo.Abstractions`, `OctetLedger.Core` |
| `Octelyo.Localization` | Registre des 15 langues (liste Moneta), détection système, règles de pluriels CLDR, catalogues `.resx` (`en-US` repli, `fr-FR`), formats régionaux | Aucune |
| `Octelyo.Collector` | Processus collecteur indépendant de la GUI, verrou exclusif par dossier de données, serveur IPC local durci, journal borné, rétention quotidienne, gestion d'erreurs sans suppression de base corrompue | `Octelyo.Abstractions`, `Octelyo.Engine` |
| `Octelyo.App` | Shell Avalonia 12.2.2 MVVM connecté aux données réelles et à l'IPC du collecteur (suspension des polls quand minimisé, fermeture sans arrêter le collecteur, exports CSV/JSON, import sûr, modes Binaire/Décimal/bits/s, sélection d'interfaces avancée) | `Avalonia` 12.2.2, `CommunityToolkit.Mvvm` 8.4.2 |

## Isolation et coexistence avec OctetLedger

| Ressource | OctetLedger | Octelyo |
|---|---|---|
| Dossier Windows | `%LOCALAPPDATA%\OctetLedger` | `%LOCALAPPDATA%\Octelyo` |
| Dossier Linux | — | `$XDG_DATA_HOME/Octelyo` (ou `~/.local/share/Octelyo`) |
| Dossier macOS | — | `~/Library/Application Support/Octelyo` |
| Base SQLite | `octetledger.db` | `octelyo.db` |
| Paramètres | `settings.json` (mutex Windows) | `settings.json` (verrou fichier `.lock`) |
| IPC local | Non applicable (CLI / HTTP dashboard) | Named Pipe Windows / Unix Domain Socket (`0700`) |

Les deux logiciels lisent les compteurs réseau de manière non destructive : les exécuter simultanément ne provoque aucun conflit de verrouillage ni de corruption. Aucune base SQLite active n'est partagée entre les deux produits.

## Stratégie multiplateforme

- **Windows** (priorité immédiate, M1–M8) : `win-x64` et `win-arm64`.
- **Linux** (M9–M10) : adaptateurs `systemd --user` / XDG / `/proc` ou `Netlink` si nécessaire, sans modifier `Octelyo.App`.
- **macOS** (M11–M12) : adaptateurs `launchd` / `Library/Application Support` / `utun*` et compteurs macOS.

Voir [docs/ENGINE_SHARING.md](docs/ENGINE_SHARING.md) pour la comparaison complète des stratégies de partage du moteur.
