# Octelyo

**Surveillance et analyse locale du trafic réseau pour Windows, Linux et macOS.**

> **Statut actuel :** `0.9.0-beta.1` (Mission 7 — Consolidation, OctetLedger v0.13.0, optimisation et distribution Windows).
> Ce dépôt est actuellement **privé**. Aucune release ni aucun paquet public n'est publié.

## Principes

- **100 % local et privé** : aucune télémétrie, aucune publicité, aucun compte, aucune dépendance cloud.
- **Autonome** : partage le moteur `OctetLedger.Core` (v0.13.0, commit verrouillé `0670772ed9b70cbbe076fef65366a7efd21f3bc3`) via un sous-module Git, sans nécessiter l'installation d'OctetLedger ni invoquer sa CLI.
- **Stockage isolé** : base SQLite dédiée (`octelyo.db`) dans le profil utilisateur d'Octelyo, sans partage actif avec OctetLedger.
- **Multiplateforme dès la conception** : .NET 10 LTS, Avalonia UI (MIT), SQLite ; priorité Windows x64 / ARM64, puis Linux (M9–M10) et macOS (M11–M12).
- **Moindre privilège** : aucun pilote noyau personnalisé, aucun certificat payant obligatoire.
- **Licence** : GNU GPL v3.0 (compatible avec les dépendances MIT/Apache-2.0, voir [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

## État réel (0.4.0-alpha)

### Implémenté (M1 + M2 + M3 + M4)
- Consolidation M3 : importateur `OctetLedgerHistoryImporter` durci (chevauchements minute/jour, inter-interfaces, ré-import après archivage, conflits vs doublons, validation numérique, empreinte WAL anti-mutation, sauvegarde sans collision, contrôle d'intégrité avant commit) et arrêt IPC `LocalIpcServer` suivi et idempotent.
- Surveillance réseau par application (`IAppTrafficCollector` / `WindowsEtwAppTrafficCollector`) : ETW natif `Microsoft-Windows-Kernel-Network` sans pilote noyau ni dépendance NuGet, **désactivée par défaut**, zéro activité lorsqu'elle est éteinte, gestion explicite des privilèges (`ERROR_ACCESS_DENIED` → `InsufficientPrivileges` sans modification système), agrégation en mémoire, séparation du trafic tunnel VPN et du trafic non identifié, base SQLite sœur isolée (`octelyo-apps.db`) avec rétention 30 j / 2 ans.
- Interface **Applications** fonctionnelle : icônes locales réelles (fallback initiales), recherche, tri (total/réception/émission/part/nom), période, graphique de tendance, panneau de détails (TCP/UDP, débits instantanés si disponibles, historique individuel), masquage sans altération des totaux, exports CSV/JSON et carte « Applications principales » de l'Accueil.
- Voir [docs/APP_MONITORING.md](docs/APP_MONITORING.md) pour le détail technique, les privilèges Windows et les limites VPN.
- Collecteur autonome (`octelyo-collector`) indépendant de l'interface graphique : survit à la fermeture de la fenêtre, verrou exclusif par dossier de données, journal borné (`collector.log`), zéro port TCP/UDP ouvert, reconnexion transparente à la réouverture.
- Communication IPC locale durcie (`LocalIpcServer` / `LocalIpcClient`) : Windows Named Pipe avec ACL explicite utilisateur courant (refus explicite `NetworkSid` et `AnonymousSid`), plafonnement à 256 Kio, délais d'attente, liste blanche stricte des commandes, versionnement de protocole et limite de connexions simultanées.
- Consentement explicite fonctionnel (case présélectionnée dans le guide initial mais aucune collecte lancée avant confirmation ; désactivation arrêtant le collecteur tout en préservant l'historique).
- Débits instantanés réels mesurés avec horloge monotone (`LiveTrafficRateService`), gestion des réinitialisations de compteurs et des sauts de veille/hibernation, distinction stricte entre vitesse nulle et mesure indisponible, réutilisable par le futur widget M5.
- Historique SQLite isolé (`octelyo.db`, schéma v6 via `OctetLedger.Core`), rétention 90 jours minutes (couvrant 48 h minute et 90 j horaire) + archives quotidiennes indéfinies, vérification d'intégrité, zéro suppression automatique de base corrompue.
- Statistiques complètes connectées à une source unique (`TrafficStatisticsService`) : 10 périodes (incluant plage personnalisée `DatePicker`), granularité adaptative, comparaison période précédente, détection des interruptions sans fabrication de données, graphiques `TrafficChartControl` qui interrompent le tracé sur les manques.
- Sélection des interfaces réseau avec mode automatique anti-double comptage et mode manuel avancé (explications lisibles par interface).
- Exports réels **CSV UTF-8 (BOM, neutralisation formules tableur)** et **JSON** (métadonnées complètes, blocage de l'export des données de démonstration).
- Import sûr d'historique OctetLedger (copie/fixture en lecture seule, prévisualisation des doublons et chevauchements ambigus, sauvegarde préalable, transaction atomique).
- Unités automatiques/fixes (`BinaryIec`, `DecimalSi`, et option `bit/s`, `kbit/s`, `Mbit/s`, `Gbit/s`).
- Acquis M2 conservés (design system, logo officiel Premium/Minimal, 3 thèmes, 4 palettes, barre latérale rétractable, 15 langues avec `fr-FR`/`en-US` complets, mode démo isolé).

### Planifié (missions ultérieures)
- Budgets, notifications et widget bureau (M5).
- Traduction complète des 13 langues restantes et gestion avancée des sauvegardes utilisateur (M6).
- Installateurs, démarrage auto définitif, mises à jour et optimisation (M7–M8).
- Collecteurs Linux (M9–M10) et macOS (M11–M12).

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
Le moteur partagé `OctetLedger.Core` reste sous licence **MIT** (Copyright © 2026–2027 Roman Cuisset).
