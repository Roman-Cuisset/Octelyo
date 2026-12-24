# Octelyo

**Surveillance et analyse locale du trafic réseau pour Windows, Linux et macOS.**

> **Statut actuel :** `0.1.0-alpha` (Mission 1 — Fondations, architecture et moteur commun).
> Ce dépôt est actuellement **privé**. Aucune release ni aucun paquet public n'est publié.

## Principes

- **100 % local et privé** : aucune télémétrie, aucune publicité, aucun compte, aucune dépendance cloud.
- **Autonome** : partage le moteur `OctetLedger.Core` (v0.12.0, commit verrouillé `a103e571b1196e56289b796b7c23a95ff6041cd2`) via un sous-module Git, sans nécessiter l'installation d'OctetLedger ni invoquer sa CLI.
- **Stockage isolé** : base SQLite dédiée (`octelyo.db`) dans le profil utilisateur d'Octelyo, sans partage actif avec OctetLedger.
- **Multiplateforme dès la conception** : .NET 10 LTS, Avalonia UI (MIT), SQLite ; priorité Windows x64 / ARM64, puis Linux (M9–M10) et macOS (M11–M12).
- **Moindre privilège** : aucun pilote noyau personnalisé, aucun certificat payant obligatoire.
- **Licence** : GNU GPL v3.0 (compatible avec les dépendances MIT/Apache-2.0, voir [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

## État réel (0.1.0-alpha)

### Implémenté (M1)
- Architecture modulaire : `Octelyo.Abstractions`, `Octelyo.Engine`, `Octelyo.Localization`, `Octelyo.Collector`, `Octelyo.App`.
- Réutilisation directe de `OctetLedger.Core` v0.12.0 (sous-module Git verrouillé, zéro duplication).
- Classification réseau et audit VPN/double comptage (synthétique + sonde lecture seule sur l'hôte).
- Application Avalonia 12 MVVM avec les 5 sections (Accueil, Statistiques, Applications, Budgets, Paramètres), thèmes Clair/Sombre/Système, 4 palettes d'accentuation indépendantes et raccourcis clavier (`Ctrl+1` à `Ctrl+5`).
- Infrastructure d'internationalisation pour 15 langues (liste alignée sur Moneta), catalogues complets `en-US` et `fr-FR`, repli vers l'anglais, règles de pluriels CLDR, basculement à chaud.
- Collecteur autonome minimal en ligne de commande (`octelyo-collector --once | --status | --version`), indépendant de l'interface graphique.
- Suite de tests automatisés (`Octelyo.Engine.Tests` et `Octelyo.App.Tests` avec rendu Avalonia headless).
- Workflow CI GitHub Actions Windows x64 et ARM64 natif.

### Planifié (missions ultérieures)
- Identité visuelle finale et logo définitif (M2).
- Collecte complète, IPC local sécurisé, historique et graphiques statistiques (M3).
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
