# Feuille de route — Octelyo

> Les jalons M2 à M12 sont prévisionnels et pourront être ajustés selon les résultats techniques.

| Jalon | Intitulé | Version cible | Statut |
|---|---|---|---|
| **M1** | Fondations et moteur commun | `0.1.0 Alpha` | Validé (`f5775ed`) |
| **M2** | Interface graphique et identité visuelle (logo définitif) | `0.2.0 Alpha` | Validé (`434a819`) |
| **M3** | Collecte continue, historique persistant et statistiques réelles | `0.3.0 Alpha` | Validé (consolidé en M4) |
| **M4** | Surveillance par application | `0.4.0 Alpha` | Livré (code & tests ; capture ETW réelle soumise aux privilèges Windows) |
| **M5** | Budgets, notifications et widget | `0.5.0 Alpha` | Planifié |
| **M6** | Paramètres, données et internationalisation (15 langues) | `0.6.0 Alpha` | Planifié |
| **M7** | Installation et optimisation | `0.9.0 Beta` | Planifié |
| **M8** | Qualification finale Windows | `1.0.0` | Planifié |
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
