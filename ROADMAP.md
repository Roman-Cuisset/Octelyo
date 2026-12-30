# Feuille de route — Octelyo

> Les jalons M2 à M12 sont prévisionnels et pourront être ajustés selon les résultats techniques.

| Jalon | Intitulé | Version cible | Statut |
|---|---|---|---|
| **M1** | Fondations et moteur commun | `0.1.0 Alpha` | Validé (`f5775ed`) |
| **M2** | Interface graphique et identité visuelle (logo définitif) | `0.2.0 Alpha` | Validé (`434a819`) |
| **M3** | Collecte continue, historique persistant et statistiques réelles | `0.3.0 Alpha` | Validé (consolidé en M4) |
| **M4** | Surveillance par application (consolidation ABI, PID, agrégation, persistance) | `0.4.0 Alpha` | Consolidé (qualification ETW élevée à exécuter) |
| **M5** | Budgets, notifications et widget | `0.5.0 Alpha` | Validé (consolidé en M6) |
| **M6** | Paramètres, données, sauvegardes et internationalisation (15 langues) | `0.6.0 Alpha` | Implémenté et qualifié x64 (CI ARM64 à confirmer) |
| **M7** | Consolidation, intégration OctetLedger v0.13.0, optimisation et distribution Windows | `0.9.0-beta.1` | Implémenté et qualifié x64 (bêta privée, non publiée) |
| **M8** | Qualification finale Windows (endurance, OctetLedger v0.14.0, ARM64 CI, `1.0.0-rc.3`) | `1.0.0` | En cours (Phase C terminée, prêt pour décision stable) |
| **M9** | Collecteur Linux et intégration système | Prévisionnel | Planifié |
| **M10** | Qualification Linux et distribution | Prévisionnel | Planifié |
| **M11** | Collecteur macOS et intégration système | Prévisionnel | Planifié |
| **M12** | Qualification macOS et distribution | Prévisionnel | Planifié |

## Objectifs de distribution prévus à terme

- **Windows** : MSI, ZIP, WinGet, et étude du Microsoft Store.
- **Linux** : DEB, RPM, AppImage, TAR.GZ, et étude de Flatpak.
- **macOS** : DMG, ZIP, et étude de Homebrew Cask.

## Objectifs préliminaires de performance (à mesurer dès M3/M7)

Ces valeurs sont des **cibles** et non des résultats acquis :

- Collecteur seul : ~20 Mo RAM (max souhaité 40 Mo), CPU moyen ~0,1 % (max souhaité 0,5 %).
- Interface graphique ouverte : ~100 Mo RAM (max souhaité 180 Mo).
- Démarrage de l'interface : cible 1 s (max souhaité 2 s).

## Backlog d'améliorations UI et ergonomiques (post-M4 Alpha)

Points identifiés lors de la revue des captures d'écran `0.4.0-alpha` (aucune refonte graphique engagée en M4) :

- Descriptions tronquées dans les cartes de synthèse et sous-titres.
- Colonnes redimensionnables dans les tableaux Statistiques et Applications.
- Traduction complète des catégories applicatives (`Browser`, `Dev`, `System`, `Other`, `Media`, `Comms`, `Sync`).
- Traduction des états réseau (`Up` / `Down`).
- Contraste accru du champ de recherche dans Applications.
- Procédure guidée et compréhensible d'activation des privilèges ETW (`Performance Log Users` / mode Administrateur).
- Clarification du graphique circulaire de la fiche application afin de distinguer explicitement la répartition **réception / envoi** de la **part de l'application dans le trafic total attribué**.

## Backlog M7 (préparation `0.9.0-beta`)

- Installateurs MSI et ZIP Windows.
- Préparation WinGet.
- Démarrage automatique avec la session.
- Vérification et installation des mises à jour avec consentement explicite.
- Désinstallation standard et complète.
- Optimisation mémoire du widget (référence M5 : 113,21 Mo vs objectif ≤ 80 Mo) et de l'interface principale (157,93 Mo).
- Mesures CPU stabilisées et profilage Avalonia, Skia et polices.
- Accessibilité approfondie.
- Qualification réelle des notifications (session interactive prolongée).
- Vérifications ETW élevées, VPN actif et pertes sous charge (si non réalisables sans modification non autorisée de l'environnement).

## Obligations M8 (`1.0.0`)

- Qualification finale native Windows x64 et ARM64 (CI validée).
- Collecte continue prolongée de 72 heures (104,95 h validées sur v0.13.0 ; validation complémentaire ciblée recommandée après migration v0.14.0).
- Intégration d'OctetLedger v0.14.0 (`cdb8038`, schéma SQLite v7) effectuée dans `1.0.0-rc.3`.
