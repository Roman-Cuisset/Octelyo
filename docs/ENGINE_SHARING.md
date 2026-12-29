# Stratégie de partage du moteur commun

## Décision retenue (M1 — 0.1.0-alpha)

**Sous-module Git verrouillé sur un commit exact** dans `deps/octet-ledger`, pointant vers `https://github.com/Roman-Cuisset/octet-ledger.git` au tag `v0.13.0` (commit `0670772ed9b70cbbe076fef65366a7efd21f3bc3`).

`Octelyo.Engine` référence directement le projet bibliothèque :

```xml
<ProjectReference Include="..\..\deps\octet-ledger\src\OctetLedger.Core\OctetLedger.Core.csproj" />
```

## Comparaison des options évaluées

| Critère | Sous-module Git verrouillé *(retenu M1)* | Paquet NuGet (GitHub Packages) | Copie dans Octelyo | Troisième dépôt |
|---|---|---|---|---|
| Zéro modification d'OctetLedger `v0.12.0` | Oui | Non (nécessite pack + publish) | Oui | Non |
| Aucune publication de paquet/release | Oui | Non (interdit en M1) | Oui | Non |
| Reproductibilité (commit immuable) | Oui (`0670772`) | Oui (version SemVer) | Fragile | Oui |
| Zéro divergence de code | Oui | Oui | Non (rejeté) | Oui |
| Zéro chemin absolu local | Oui | Oui | Oui | Oui |
| Autonomie d'installation | Oui (`OctetLedger.Core.dll` embarquée) | Oui | Oui | Oui |
| Compatibilité CI GitHub Actions (dépôt privé → sous-module public) | Oui (`submodules: recursive`) | Oui (avec token) | Oui | Oui |
| Évolution future | Passage propre vers NuGet en M3+ | Cible possible après v0.13 | Non | Inutile aujourd'hui |

## Compatibilité juridique

- `OctetLedger` et `OctetLedger.Core` sont sous licence **MIT** (Copyright © 2026–2027 Roman Cuisset).
- `Octelyo` est sous licence **GNU GPL v3.0**.
- La licence MIT est **totalement compatible** avec l'intégration dans un produit GPL-3.0, à condition de préserver la notice de copyright et le texte MIT d'origine (documenté dans [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)).
- Aucune licence existante d'OctetLedger n'a été modifiée.

## Séparation logique et limites identifiées dans `OctetLedger.Core` v0.12.0

| Composant | Statut | Observation |
|---|---|---|
| `NetworkInterfaceSnapshot` | Réutilisé tel quel | Contrat immuable multiplateforme |
| `NetworkInterfaceReader` | Réutilisé tel quel | Utilise `GetIPStatistics()` (IPv4 + IPv6) et déduplique les filtres Windows |
| `NetworkInterfaceSelector` | Réutilisé + enrichi dans `Octelyo.Engine` | Limite identifiée sur noms Unix alphanumériques (`tailscale0`) si type = `Ethernet` |
| `TrafficRateCalculator` | Réutilisé tel quel | Refuse la soustraction entre deux interfaces distinctes, gère les transitions DST |
| `TrafficStore` / `TrafficDatabaseSchema` | Réutilisé avec chemin explicite (`octelyo.db`) | Schéma v6, sauvegardes cohérentes, restauration atomique, rétention. `application_id = OLDG` conservé |
| `TrafficReport` | Réutilisé tel quel | Exclut VPN/virtuels par défaut, conserve les lignes physiques séparées |
| `AppDataPaths` | Non utilisé par Octelyo | Remplacé par `OctelyoPlatformPaths` |
| `OctetLedgerSettings` | Non utilisé par Octelyo | Remplacé par `OctelyoSettingsStore` (verrou fichier multiplateforme) |
| `CollectorTaskManager` | Spécifique Windows / CLI | Non utilisé par Octelyo (`schtasks.exe`, `reg.exe`, `octetledger.exe`, launcher embarqué) |
| `BoundedCollectorLog` | Interne CLI/Core | Utilise un mutex préfixé `Local\` (à abstraire lors de M9 Linux / M11 macOS) |
| `UpdateChecker` | Spécifique CLI | URL codée en dur vers `Roman-Cuisset/octet-ledger` |

## Résolution du SDK .NET

- `Octelyo/global.json` épingle `10.0.100` avec `rollForward: "latestFeature"` (build reproductible sur tout SDK .NET 10.x).
- `deps/octet-ledger/global.json` épingle `10.0.405` avec `rollForward: "latestPatch"` et n'est **jamais modifié** par Octelyo.
- Lors des compilations depuis la racine d'Octelyo, le SDK résout `global.json` depuis le répertoire courant (`Octelyo/global.json`). Les deux projets restent ainsi compatibles sans modification du sous-module.

## Audit ciblé M3 (0.3.0-alpha)

Réutilisation directe confirmée sans aucune modification du sous-module `v0.12.0` :
- **Persistance & rétention** : `TrafficStore` (schéma v6, `application_id = OLDG`, `PRAGMA synchronous = FULL`, `busy_timeout = 5000`, `BEGIN IMMEDIATE` dans `CollectCurrent` pour sérialiser lecture compteur + écriture).
- **Stratégie historique M3** : `OctetLedger.Core` ne possède pas de table `traffic_hour` dédiée ; `traffic_minute` est donc conservée **90 jours** par défaut (ce qui couvre les ~48 h à la minute ET les agrégats horaires jusqu'à 90 jours sans migration ni duplication de schéma), puis archivée indéfiniment dans `traffic_archive_day` via `ApplyRetention`.
- **Débits instantanés** : `TrafficRateCalculator` utilise `DateTimeOffset` (horloge murale). Pour M3, `Octelyo.Engine.LiveTrafficRateService` utilise une **horloge monotone** (`Stopwatch.GetTimestamp()` / `GetElapsedTime()`) afin d'être insensible aux changements d'heure/NTP.
- **Écriture disque** : le collecteur écrit toutes les 60 s par défaut (zéro écriture à chaque rafraîchissement UI ; fenêtre maximale théorique de perte en cas de coupure brutale : ≤ 60 s).
- **Import** : compatibilité exacte du schéma v6 exploitée par `OctetLedgerHistoryImporter` (lecture seule source, sauvegarde préalable, dédoublonnage strict et signalement des chevauchements ambigus).

## Évolution recommandée (sans modification de `main` OctetLedger en M1/M2/M3)

Lorsque le propriétaire souhaitera faire évoluer le moteur commun (v0.13+), dans une branche isolée d'OctetLedger :
1. Ajouter les métadonnées NuGet (`PackageId`, `Version`, `IsPackable=true`) à `OctetLedger.Core`.
2. Assouplir `ContainsMarker` dans `NetworkInterfaceSelector` pour détecter les préfixes Unix suivis de chiffres (`tailscale0`, `wg0`, `tun0`, `utun3`, `docker0`, `veth*`, `br-*`).
3. Extraire `CollectorTaskManager` (spécifique Windows) hors de `OctetLedger.Core` pour une bibliothèque multiplateforme pure.
4. Permettre un `application_id` SQLite configurable si un schéma distinct devient souhaitable.

## Mutualisation future des moteurs multiplateformes et applicatifs dans `OctetLedger` (décision M4)

Il a été décidé qu'`OctetLedger` deviendra à terme la source commune des moteurs de mesure réseau (Windows, Linux, macOS) utilisés par Octelyo. Octelyo conservera son interface Avalonia, ses budgets, ses notifications, son widget et ses préférences utilisateur.

**Aucune modification n'est effectuée dans `OctetLedger` pendant la consolidation M4.**

### Composants transférables vers `OctetLedger` (aucune dépendance UI / Avalonia)

| Composant actuel (`Octelyo.Engine` / `Octelyo.Abstractions`) | Rôle | Transfert futur |
|---|---|---|
| `AppMonitoringContracts.cs` (`IAppTrafficCollector`, `AppIdentityInfo`, `AppTrafficBucket`, `AppFlushBatch`, `AppMonitoringStatusSnapshot`) | Contrats indépendants de l'OS | Oui (cœur commun) |
| `AppTrafficAggregator.cs` | Agrégation bornée, persistance deux phases, débits monotones multi-consommateurs | Oui (cœur commun) |
| `ProcessIdentityResolver.cs` | Identité stable hachée non-PID, anti-réutilisation PID, heuristique VPN | Oui (adaptateurs OS séparés) |
| `WindowsEtwAppTrafficCollector.cs` | Backend Windows ETW `Microsoft-Windows-Kernel-Network` | Oui (`OctetLedger.Platform.Windows` ou `#if`) |
| `AppTrafficHistoryStore.cs` | Stockage SQLite par application et rétention | Oui (optionnel ou dédié) |
| `OctetLedgerHistoryImporter.cs`, `AppIconService.cs`, `Octelyo.App`, `Octelyo.Localization` | Produit Octelyo | **Restent dans Octelyo** |

### Contrats à stabiliser avant migration

- Interface `IAppTrafficCollector` strictement indépendante de l'OS et de l'UI (pas de référence Avalonia, pas d'icônes, pas de localisation dans le moteur).
- Confirmation explicite de persistance (`DrainPendingBatch` → `ConfirmBatchPersisted` / `RequeueBatchAfterFailure`).
- Instantanés de débits non destructifs multi-consommateurs basés sur horloge monotone.
- Compteurs de diagnostic non sensibles (`DecodeErrors`, `InvalidEvents`, `UnrecognizedEvents`, `OverflowDroppedEvents`).

### Contrainte de licence

`Octelyo` est sous **GNU GPL v3.0**, tandis qu'`OctetLedger.Core` est sous **MIT**. Tout déplacement de code de surveillance par application depuis Octelyo vers OctetLedger nécessite une publication/contribution volontaire sous licence **MIT** par son auteur/titulaire des droits (Roman Cuisset) afin de préserver la licence MIT d'OctetLedger.
