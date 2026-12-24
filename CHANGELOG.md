# Changelog

Toutes les modifications notables d'Octelyo sont documentées dans ce fichier.
Le format suit [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) et le versionnement sémantique.

## [0.1.0-alpha] - 2026-12-24 (Mission 1)

### Ajouté
- Création de la solution .NET 10 LTS modulaire (`Octelyo.slnx`).
- Référencement reproductible du moteur commun `OctetLedger.Core` via le sous-module Git `deps/octet-ledger` verrouillé sur le tag `v0.12.0` (commit `a103e571b1196e56289b796b7c23a95ff6041cd2`).
- Contrats multiplateformes (`Octelyo.Abstractions`) et adaptateur isolé (`Octelyo.Engine`) avec chemins par OS et stockage de paramètres atomique.
- Audit détaillé des scénarios VPN et anti-double comptage ([docs/VPN_AUDIT.md](docs/VPN_AUDIT.md)) et stratégie de partage du moteur ([docs/ENGINE_SHARING.md](docs/ENGINE_SHARING.md)).
- Infrastructure d'internationalisation (`Octelyo.Localization`) alignée sur les 15 langues de Moneta, catalogues `en-US` (repli) et `fr-FR` complets, règles de pluriels CLDR, formats régionaux indépendants et basculement à chaud.
- Collecteur autonome minimal (`Octelyo.Collector`) sans dépendance graphique.
- Application initiale Avalonia 12.2.2 MVVM (`Octelyo.App`) avec 5 sections, modes Clair/Sombre/Système, 4 palettes d'accentuation indépendantes, raccourcis `Ctrl+1`..`5` et accessibilité initiale.
- Tests unitaires, tests VPN synthétiques et sonde lecture seule, tests d'internationalisation et tests UI Avalonia headless avec captures PNG.
- Documentation complète et workflow CI GitHub Actions Windows x64 / ARM64.
- Licence GNU GPL v3.0 vérifiée compatible avec les dépendances MIT et Apache-2.0.

### Non inclus (prévu dans les missions suivantes)
- Logo définitif et design détaillé (M2).
- Collecte continue supervisée, IPC local et graphiques historiques (M3).
- Surveillance par application (M4), budgets/widget (M5), 13 traductions complémentaires (M6).
