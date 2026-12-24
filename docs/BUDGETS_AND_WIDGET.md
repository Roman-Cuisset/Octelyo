# Budgets, prévisions, notifications et widget bureau — Octelyo (M5)

Ce document décrit l'architecture, les garanties d'exactitude, le comportement hors-ligne et les limites connues des fonctionnalités introduites dans **Octelyo `0.5.0-alpha`**.

## 1. Stockage isolé (`octelyo-budgets.db`)

- Base SQLite dédiée : `%LOCALAPPDATA%\Octelyo\octelyo-budgets.db` (`application_id = 0x4F435442`, `user_version = 1`).
- **Pourquoi séparée d'`octelyo.db` ?** `TrafficDatabaseSchema.Validate` dans `OctetLedger.Core` v0.12.0 rejette strictement toute table inconnue. Conserver une base sœur évite toute modification ou duplication du sous-module.
- Sauvegarde pré-migration automatique et migration transactionnelle (`PRAGMA journal_mode = WAL`, `PRAGMA synchronous = FULL`, `PRAGMA foreign_keys = ON`).
- Aucun budget n'est créé automatiquement au premier lancement.
- Les budgets sont **strictement informatifs** : Octelyo ne bloque, ne ralentit et ne modifie jamais les connexions réseau.
- Le mode démonstration n'écrit jamais dans `octelyo-budgets.db` et ne déclenche jamais de notification réelle.

Tables principales :
1. `budgets` : définitions complètes (`limit_bytes` en octets entiers, `display_unit`, `period_kind`, `reset_day`, `direction`, `scope_kind`, `interface_id`, `thresholds_json`, `notifications_enabled`, `limit_revision`).
2. `budget_notification_log` : journal persistant de déduplication avec contrainte `UNIQUE(budget_id, period_start_utc, threshold_percent, limit_revision)`.
3. `budget_history_event` : historique des seuils atteints, dépassements et renouvellements (conservé même après suppression d'un budget).
4. `budget_period_state` : dernier état de période connu permettant de détecter les renouvellements même après redémarrage du collecteur.

## 2. Étude des budgets par application

Conformément à la décision M5, les **budgets par application sont volontairement reportés** :
- Le moteur Windows ETW (M4) exige les droits Administrateur ou l'appartenance au groupe `Performance Log Users`.
- La qualification ETW élevée réelle n'est pas encore achevée sur cette machine.
- Présenter un budget par application sur une mesure potentiellement partielle ou non privilégiée induirait l'utilisateur en erreur.
- Les budgets M5 s'appuient donc exclusivement sur les compteurs OS physiques (`octelyo.db` via `OctetLedger.Core`), disponibles sans privilèges élevés.

## 3. Calculs de période et prévisions locales déterministes

- Tous les volumes sont calculés en **octets entiers (`long`)** indépendamment de l'unité d'affichage (`Mio/Gio/Tio` ou `Mo/Go/To`).
- Périodes gérées avec fuseau horaire explicite (`TimeZoneInfo`), transitions d'heure d'été (DST), années bissextiles (`29/02`) et jours de renouvellement personnalisés (`1..7` hebdomadaire ISO, `1..31` mensuel borné au dernier jour du mois).
- **Couverture réelle et absences de collecte** : la durée couverte (`coveredSeconds`) est déduite des intervalles effectivement échantillonnés (dédoublonnés entre interfaces et bornés par les interruptions `unknown_collection_gap`). Les périodes sans collecte ne sont **jamais** assimilées à une consommation nulle.
- **Seuils minimaux de prévision** :
  - Quotidien : ≥ 15 min couvertes, ≥ 5 % écoulé, ≥ 25 % de couverture.
  - Hebdomadaire : ≥ 2 h couvertes, ≥ 3 % écoulé, ≥ 25 % de couverture.
  - Mensuel : ≥ 6 h couvertes, ≥ 2 % écoulé, ≥ 20 % de couverture.
  - En dessous : la prévision affiche explicitement **« Données insuffisantes »**.
- **Formule** : `prévision = consommé + (consommé / secondes_couvertes) × secondes_restantes`.

## 4. Notifications natives et déduplication

- Abstraction multiplateforme : `INotificationService` (`PlatformNotificationServiceFactory`).
- **Windows** : `WindowsShellNotificationService` via l'API native `Shell_NotifyIconW` (`NIF_INFO` + `NIIF_RESPECT_QUIET_TIME`).
  - Sur Windows 10/11, le Shell affiche les notifications `NIF_INFO` via le centre de notifications tout en respectant le mode Ne pas déranger / Assistant de concentration.
  - Ne nécessite **aucun certificat payant**, **aucun MSIX**, **aucune modification du registre**, **aucun pilote**, **aucun paquet NuGet** et **aucun processus permanent supplémentaire**.
  - Exécuté directement par le collecteur autonome (`octelyo-collector`) : fonctionne même fenêtre principale fermée.
  - **Anti-avalanche** : si plusieurs seuils sont franchis simultanément (ex. saut de 0 % à 120 %), une **seule** notification consolidée est émise pour le seuil le plus élevé, et tous les seuils inférieurs sont enregistrés comme traités dans `budget_notification_log`.
  - **Renommage vs modification de limite** : renommer un budget ne réinitialise pas la déduplication ; modifier la limite, la période, le jour de renouvellement, le sens, le périmètre ou les seuils incrémente `limit_revision`.
  - **Limites connues Windows** : en session non interactive (Session 0 / service sans bureau), ou si les notifications d'application sont désactivées dans les paramètres Windows, `Shell_NotifyIconW` peut échouer ou être silencieux ; le résultat exact (`Delivered`, `Unavailable`, `Failed`, `SuppressedOrQuiet`) est alors journalisé honnêtement sans crash.
- **Linux / macOS** : `UnsupportedPlatformNotificationService` (repli honnête jusqu'à M9/M11).

## 5. Architecture du widget bureau

- **Choix retenu** : fenêtre indépendante `DesktopWidgetWindow` dans `Octelyo.App` coordonnée par `DesktopShellCoordinator` (`ShutdownMode.OnExplicitShutdown`) avec support du mode autonome `--widget`.
- **Justification** :
  - Zéro duplication de code Avalonia, de thèmes, de palettes ni de localisation.
  - À la fermeture de `MainWindow` lorsque le widget est actif, `MainWindow` et `MainWindowViewModel` sont **réellement fermés et libérés** (`desktop.MainWindow = null`, `Dispose()`, GC non bloquant).
  - Réouverture instantanée de la fenêtre principale depuis le widget.
  - **Zéro second moteur de collecte** : le widget interroge l'endpoint IPC local sécurisé du collecteur unique (`get_rates` / `status`), réutilisant `LiveTrafficRateService` sans dépendance ETW.
  - Lorsque ni le widget ni la fenêtre principale ne sont visibles, **aucun échantillonnage instantané supplémentaire** n'est déclenché.
- **Deux modes** modifiables à chaud : **Compact** (`256 × 74`) et **Graphique** (`296 × 160`, tampon mémoire borné à 48 échantillons).
- Désactivé par défaut. Position mémorisée, gestion multi-écrans et récupération automatique si un écran secondaire est déconnecté.
