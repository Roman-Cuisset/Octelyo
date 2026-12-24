# Octelyo

**Surveillance et analyse locale du trafic réseau pour Windows, Linux et macOS.**

> **Statut actuel :** `0.2.0-alpha` (Mission 2 — Interface graphique, identité visuelle et design system).
> Ce dépôt est actuellement **privé**. Aucune release ni aucun paquet public n'est publié.

## Principes

- **100 % local et privé** : aucune télémétrie, aucune publicité, aucun compte, aucune dépendance cloud.
- **Autonome** : partage le moteur `OctetLedger.Core` (v0.12.0, commit verrouillé `a103e571b1196e56289b796b7c23a95ff6041cd2`) via un sous-module Git, sans nécessiter l'installation d'OctetLedger ni invoquer sa CLI.
- **Stockage isolé** : base SQLite dédiée (`octelyo.db`) dans le profil utilisateur d'Octelyo, sans partage actif avec OctetLedger.
- **Multiplateforme dès la conception** : .NET 10 LTS, Avalonia UI (MIT), SQLite ; priorité Windows x64 / ARM64, puis Linux (M9–M10) et macOS (M11–M12).
- **Moindre privilège** : aucun pilote noyau personnalisé, aucun certificat payant obligatoire.
- **Licence** : GNU GPL v3.0 (compatible avec les dépendances MIT/Apache-2.0, voir [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

## État réel (0.2.0-alpha)

### Implémenté (M1 + M2)
- Identité visuelle officielle **Octelyo** (`octelyo` en minuscules géométriques arrondies, zéro occurrence d'« octiva ») : déclinaisons SVG/PNG **Premium** et **Ultra-minimal**, fonds clairs/sombre, transparence alpha réelle, `octelyo.ico` Windows multi-résolutions (`16–256 px`), icônes tray, Linux (`hicolor`) et macOS.
- Design system centralisé Avalonia 12 (`docs/DESIGN_SYSTEM.md`, `DesignTokens.axaml`, `Icons.axaml`, `OctelyoStyles.axaml`) avec 12 combinaisons thème × palette vérifiées WCAG 2.2 AA.
- Fenêtre principale moderne avec barre de titre personnalisée (redimensionnement et Snap Windows natifs préservés), plein écran `F11`, restauration sécurisée multi-écrans/DPI et barre latérale rétractable (`Ctrl+1` à `Ctrl+5`).
- 5 sections complètes dans leur structure applicative : **Accueil**, **Statistiques**, **Applications**, **Budgets** et **Paramètres** (5 catégories), plus l'accueil de **première utilisation** respectant le consentement préalable.
- Contrôles graphiques natifs légers sans dépendance commerciale : `OctelyoLogo`, `TrafficChartControl` (aires/courbes/barres, infobulles régionales, zoom molette), `SparklineControl` et `DonutSplitControl`.
- Mode démonstration explicite et strictement isolé en mémoire (données synthétiques déterministes jamais écrites dans SQLite).
- Infrastructure M1 préservée : `OctetLedger.Core` v0.12.0 verrouillé (`a103e57`), collecteur autonome minimal, 15 langues (catalogues `en-US` et `fr-FR` complets pour M2).
- CI GitHub Actions Windows x64 et ARM64 natif migrée vers les actions Node.js 24 (`checkout@v7`, `setup-dotnet@v6`, `upload-artifact@v7`).

### Planifié (missions ultérieures)
- Collecte continue, IPC local sécurisé, historique SQLite et statistiques réelles (M3).
- Surveillance par application (M4).
- Budgets, notifications et widget bureau (M5).
- Traduction complète des 13 langues restantes et gestion avancée des données (M6).
- Installateurs, optimisation et qualification Windows/Linux/macOS (M7–M12).

Voir [ROADMAP.md](ROADMAP.md) pour le détail complet.

## Développement local

Prérequis : SDK .NET 10 (`global.json`), Git avec sous-modules.

```powershell
git clone --recurse-submodules https://github.com/Roman-Cuisset/Octelyo.git
cd Octelyo
dotnet restore Octelyo.slnx
dotnet build Octelyo.slnx --configuration Release --no-restore
dotnet test Octelyo.slnx --configuration Release --no-build
dotnet run --project src/Octelyo.App/Octelyo.App.csproj
```

Voir également [scripts/dev.ps1](scripts/dev.ps1) et [scripts/qualify.ps1](scripts/qualify.ps1).

## Licence

Octelyo est distribué sous licence **GNU General Public License v3.0** ([LICENSE](LICENSE)).
Le moteur partagé `OctetLedger.Core` reste sous licence **MIT** (Copyright © 2026 Roman Cuisset).
