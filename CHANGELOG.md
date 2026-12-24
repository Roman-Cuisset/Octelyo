# Changelog

Toutes les modifications notables d'Octelyo sont documentées dans ce fichier.
Le format suit [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) et le versionnement sémantique.

## [0.2.0-alpha] - 2026-12-24 (Mission 2)

### Ajouté
- Identité visuelle officielle vectorisée dans `assets/branding/` (variantes **Premium** et **Minimal**, mot-symbole **`octelyo`**, fonds clair/sombre, transparence alpha réelle, PNG `16–1024 px`, `octelyo.ico`, tray, Linux `hicolor`, macOS).
- Design system centralisé (`docs/DESIGN_SYSTEM.md`, `DesignTokens.axaml`, `Icons.axaml`, `OctelyoStyles.axaml`) et contrastes ajustés WCAG 2.2 AA sur les 12 combinaisons thème × palette.
- Contrôles graphiques natifs réutilisables sans dépendance NuGet supplémentaire : `OctelyoLogo`, `TrafficChartControl` (aires/courbes/barres, infobulles régionales, zoom molette), `SparklineControl`, `DonutSplitControl`.
- Fenêtre principale avec barre de titre personnalisée, plein écran (`F11`), mémorisation de la taille/position sécurisée multi-écrans (`WindowPlacementService`) et barre latérale rétractable responsive.
- Écrans **Accueil**, **Statistiques** (10 périodes, filtre interface/flux, type de graphique, tableau détaillé), **Applications** (recherche, tri, panneau de détails, état désactivé honnête), **Budgets** (état vide, cartes, prévisions, création désactivée) et **Paramètres** en 5 catégories (**Apparence**, **Général**, **Collecte**, **Données**, **À propos**).
- Accueil de **première utilisation** axé consentement (collecte, démarrage auto et surveillance par application désactivés par défaut, zéro télémétrie).
- Mode démonstration explicite et déterministe strictement isolé en mémoire (`DemoDataProvider`), sans écriture SQLite.
- Catalogues `en-US` et `fr-FR` complets pour l'ensemble du périmètre M2 (15 langues conservées, 13 en repli anglais jusqu'à M6).
- Nouveaux tests unitaires et Avalonia headless couvrant contrastes WCAG, isolation démo, placement multi-écrans, onboarding, unités régionales et intégrité des ressources de marque.

### Modifié
- Workflow GitHub Actions CI mis à jour vers Node.js 24 (`actions/checkout@v7`, `actions/setup-dotnet@v6`, `actions/upload-artifact@v7`).
- Version applicative portée à `0.2.0-alpha.1`.

### Non inclus (prévu dans les missions ultérieures)
- Collecte continue supervisée, IPC local et données historiques réelles (M3).
- Surveillance par application (M4), budgets/notifications/widget (M5), 13 traductions complémentaires (M6).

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
