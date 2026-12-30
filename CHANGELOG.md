# Changelog

Toutes les modifications notables d'Octelyo sont documentées dans ce fichier.
Le format suit [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) et le versionnement sémantique.

## [1.0.0-rc.3] - 2026-12-30 (M8 Phase C)

### Modifié / Intégré
- **Moteur commun `OctetLedger.Core` v0.14.0** (`cdb803818c984640f0724449afc852d52142a2de`, licence MIT) : migration automatique et transactionnelle du schéma SQLite **v6 → v7** (`WITHOUT ROWID`, `adapter_key` entier, `minute_epoch`/`day_epoch`, encodage RLE `traffic_zero_span` pour les zéros mesurés, sauvegarde préalable `<db>.pre-v6-to-v7.bak` vérifiée). Sur une copie de la base réelle (`15,70 Mio`, 63 350 lignes), les totaux RX/TX sont strictement identiques bit-à-bit, les 50 329 zéros mesurés sont compactés en 1 250 plages, et un `VACUUM` explicite (53 ms) réduit le fichier à **`1,07 Mio` (-93,2 %)**.
- **Suppression du SQL dupliqué dans `OctetLedgerEngineAdapter` & `TrafficStatisticsService`** : réutilisation directe des nouvelles API indexées `ListInterfaces()`, `ReadBucketsRange(TrafficQueryFilter)`, `GetFirstAvailableDateUtc()`, `GetStorageStatistics()` et `RunMaintenance()`.
- **Maintenance quotidienne non bloquante (`Octelyo.Collector`)** : exécution quotidienne de `store.RunMaintenance(checkpointWal: true, optimize: true)` après la rétention (aucun `VACUUM` automatique).
- **Importateur `OctetLedgerHistoryImporter`** : compatibilité complète avec le schéma v7 (`adapter_key`, `minute_epoch`, `day_epoch`, `traffic_zero_span`) en source et en cible, tout en conservant la lecture des bases héritées v1–v6 et la protection des lignes de base actives.
- **Correction du blocage IPC de démarrage (`LocalIpcTransport`)** : sonde Win32 `WaitNamedPipeW` rapide (~120 ms max au lieu de 3 000 ms par tentative) lorsque le collecteur est arrêté, supprimant les ~9 s d'attente avant lancement du collecteur.
- **Graphique « Évolution du trafic (aujourd'hui) » (`TrafficStatisticsService` / `TrafficChartControl`)** : signalement honnête des seaux de rattrapage après interruption prolongée (`longest_interval_seconds > 3600` → précision `long_interval` + avertissement dans l'infobulle, totaux exacts préservés sans invention ni interpolation) et suppression de la fausse infobulle « données manquantes » sur les heures futures.

## [1.0.0-rc.2] - 2026-12-29 (M8 Phase B)

### Corrigé / Optimisé
- **Démarrage et réactivité** : extraction des 4 pages secondaires en `UserControl` chargés à la demande (`StatisticsView`, `ApplicationsView`, `BudgetsView`, `SettingsView`), requêtes SQLite déplacées hors du thread UI avec annulation (`CancellationTokenSource`), polling adaptatif (2 s Accueil / 5 s arrière-plan), notifications `OnPropertyChanged` différentielles, compilation native `PublishReadyToRun=true` (démarrage réel divisé par ~6,8 sur la base réelle).
- **Interface Windows 11** : suppression de la bande grise DWM au-dessus de la barre de titre personnalisée (`ExtendClientAreaToDecorationsHint="True"`, `ExtendClientAreaTitleBarHeightHint="-1"`).
- **Tests & métadonnées** : `InformationalVersion` aligné exactement sur le commit Git propre.

## [1.0.0-rc.1] - 2026-12-24 (M8 Phase A)

### Modifié / Corrigé
- Correction de la barre latérale (`AppTagline` empilé avec retour à la ligne), harmonisation de version dans les 15 catalogues `.resx`, précochage UI uniquement du démarrage automatique dans le guide initial, cohérence multi-bases des sauvegardes/restaurations, et ajout du moniteur d'endurance autonome (`104,95 h` de collecte continue vérifiée dans SQLite).

## [0.9.0-beta.1] - 2026-12-24 (Mission 7)

### Modifié / Intégré
- **Moteur commun `OctetLedger.Core` v0.13.0** (`0670772ed9b70cbbe076fef65366a7efd21f3bc3`, licence MIT) : intégration sans rupture des API v0.12.0 ni du schéma SQLite v6 ; réutilisation directe de `NetworkInterfaceClassifier` (résolution native des interfaces Unix/VPN/virtuelles telles que `tailscale0`, `wg0`, `utun*`, `docker0`). Les moteurs Linux/macOS restent non déclarés opérationnels dans Octelyo jusqu'à M9–M12.
- **Sauvegardes et restaurations (`OctelyoBackupService`)** : élimination du TOCTOU entre validation et extraction (copie privée unique), plafonds dédiés pour `manifest.json` (64 Kio) et `settings.json` (1 Mio), suivi réel des octets décompressés indépendamment des en-têtes ZIP, validation complète de `settings.json` et des métadonnées manifeste/SQLite, refus d'écrasement silencieux, journal de restauration `in_progress` → `post_restore`, préservation du consentement et non-réactivation involontaire des options sensibles, rotation des sauvegardes automatiques basée sur la lecture du manifeste (`isAutomatic == true`) plutôt que sur le seul préfixe de nom.
- **Budgets (`BudgetEvaluationService`)** : comparaisons exactes `Int128` pour les seuils (immunité aux arrondis flottants près de `long.MaxValue`), détection des archives journalières chevauchant le début de période (`period.StartUtc`), et pause avec libération des handles SQLite côté collecteur lors d'une restauration.
- **Notifications natives (`WindowsShellNotificationService`)** : distinction critique entre échec certain et résultat indéterminé après `Shell_NotifyIconW(NIM_MODIFY)` (`Unknown` sans renvoi automatique anti-doublon), sémaphore borné sur les threads STA, isolation des exceptions dans `StaticWndProc` et les callbacks de file, chargement sécurisé de l'icône Octelyo (`LoadImageW`/`DestroyIcon`), et vérification ABI complète des offsets `NOTIFYICONDATAW` 64-bit.
- **Optimisation du widget (`--widget`)** : commande IPC unique `get_widget_state` (zéro appel `NetworkInterface.GetAllNetworkInterfaces()` dans le processus widget), rendu logiciel Windows (`Win32RenderingMode.Software`) évitant le chargement d'un contexte GPU D3D11/ANGLE complet pour une fenêtre 256×74, suppression de `.WithInterFont()` en mode `--widget` Windows, cache des brosses/stylos dans `WidgetRateChartControl`, debounce 400 ms sur `SavePosition`.
- **Démarrage automatique (`AutoStartService`)** : lancement optionnel du seul collecteur `octelyo-collector.exe` à l'ouverture de session Windows (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), sans privilèges administrateur, refusé sans consentement explicite, nettoyé à la désinstallation.
- **UI & i18n (15 langues)** : contrôles Fluent (`ToggleSwitch`, `CheckBox`, `ComboBox`, `TextBox`, `Slider`, `RadioButton`) harmonisés avec la palette active, boutons destructifs explicites (`dangerBtn` + icône `⚠`), champ de recherche Applications agrandi, légende réception/envoi sur le graphique de tendance, cartes synthétiques concises avec infobulles détaillées, barre latérale élargie (`248 px`), pluriels français corrects (`L.FormatPlural`), formulations russes améliorées et version `v0.9.0-beta.1` harmonisée dans les 15 catalogues.
- **Distribution Windows & mises à jour** : installateurs WiX 6.0.2 MSI et archives portables ZIP (`win-x64`, `win-arm64`), service `UpdateService` (inactif en build privé, support signature manifeste ECDSA P-256 + HTTPS + SHA-256), brouillons WinGet (`RomanCuisset.Octelyo`) et étude de faisabilité Microsoft Store/MSIX dans [docs/DISTRIBUTION_AND_UPDATES.md](docs/DISTRIBUTION_AND_UPDATES.md).

## [0.6.0-alpha] - 2026-12-24 (Mission 6)

### Consolidé (revue technique M5)
- **`BudgetEvaluationService`** : correction de `ComputeCoveredSeconds()` lorsque les interruptions couvrent toute la période (algèbre d'intervalles fusionnés moins interruptions fusionnées, déduplication multi-interfaces, exclusion stricte des seaux futurs, gestion des archives journalières et portée d'interruption spécifique à l'interface).
- **Prévisions** : extrapolation de la période complète `(consommé / couvert) × durée_totale` incluant `EstimatedUnmeasuredPastBytes` strictement séparé des données réelles ; aucun dépassement ni alerte sur la seule base d'une prévision ; somme 128 bits saturante contre les débordements.
- **`BudgetStore` (schéma v2)** : vérification d'identité stricte refusant toute base étrangère non vide avec `application_id = 0`, validation stricte des énumérations et JSON persistés, sauvegarde pré-migration vérifiée par `PRAGMA integrity_check`, outbox transactionnelle (`Pending → Sending → AcceptedBySystem/Displayed/TemporaryFailure/UnknownAfterRestart/Expired`), nouvelles tentatives limitées (4 max, backoff exponentiel) et renouvellement de période idempotent.
- **`WindowsShellNotificationService`** : délégué `WndProc` statique épinglé, enregistrement/désenregistrement de classe avec compteur de références et vérification de `ERROR_CLASS_ALREADY_EXISTS` (1410), hachage FNV-1a (sans risque `Math.Abs(int.MinValue)`), troncature Unicode sûre sur `Rune`, suivi des callbacks natifs `NIN_BALLOON*`, états honnêtes (`AcceptedBySystem` vs `Displayed`), file asynchrone bornée et évaluation budgétaire non bloquante côté collecteur avec annulation propre.

### Ajouté
- **Sauvegardes complètes portables** (`OctelyoBackupService`) : archives ZIP avec `manifest.json` versionné (tailles, SHA-256 précisant qu'il garantit l'intégrité et non l'authenticité), instantanés SQLite WAL-safe (`BackupDatabase`), écriture atomique et vérification intégrale avant finalisation.
- **Sauvegardes hebdomadaires automatiques** (désactivées par défaut, rotation conservant les 5 dernières automatiques sans jamais supprimer les sauvegardes manuelles, dossier personnalisable).
- **Restauration sécurisée** avec garde-fous complets (traversée de répertoire, liens symboliques, archives corrompues/surdimensionnées, identité des bases, schémas futurs, contrôle d'intégrité SQLite, espace disque, sauvegarde de sécurité préalable, journal de récupération `restore-journal.json`, retour arrière automatique, réinitialisation `adapter_state` à `long.MaxValue` et expiration des notifications en attente).
- **Politique de conservation configurable** pour les données par application avec confirmation explicite en cas de réduction irréversible.
- **Exports des budgets** (CSV UTF-8 BOM anti-formule et JSON), **suppression sélective** (global, applications, budgets, réinitialisation complète) avec confirmation explicite, et **diagnostics locaux anonymisés** avec aperçu avant export.
- **Internationalisation complète des 15 langues** alignées sur Moneta (`fr-FR`, `en-US`, `ru`, `de`, `es`, `it`, `pt`, `pl`, `be`, `uk`, `nl`, `cs`, `zh-Hans`, `ja`, `tr`), **508 clés** par langue, parité stricte, paramètres `{N}` vérifiés, Unicode NFC, et notifications du collecteur localisées même interface principale fermée.
- Documentation dédiée [docs/BACKUP_AND_RESTORE.md](docs/BACKUP_AND_RESTORE.md) et mise à jour de [docs/BUDGETS_AND_WIDGET.md](docs/BUDGETS_AND_WIDGET.md).

### Amélioré (retouches UI M4/M5)
- **Budgets** : suppression du bouton Annuler redondant, masquage de l'état vide pendant la création du premier budget, confirmation avant suppression.
- **Paramètres** : traduction de tous les interrupteurs Activé/Désactivé (y compris futurs réglages désactivés), retrait des numéros de missions et du jargon technique dans l'interface utilisateur, onglet **Données** complet et **À propos** honnête (dépôt privé).
- **Applications** : descriptions sans troncature, séparateur redimensionnable (`GridSplitter`), catégories et états réseau traduits, contraste renforcé du champ de recherche, légende explicite sous le graphique circulaire.

## [0.5.0-alpha] - 2026-12-24 (Mission 5)

### Ajouté
- **Budgets réseau multi-instances** (`BudgetStore` sur base isolée `octelyo-budgets.db`, schéma v1, sauvegarde pré-migration et contrôle d'intégrité) : création, modification, activation/suspension et suppression de plusieurs budgets simultanément, sans aucun budget pré-créé au premier lancement et sans jamais bloquer ou ralentir le réseau.
- Configuration complète par budget : nom, limite exacte en octets entiers, unité (`Mio/Gio/Tio` ou `Mo/Go/To`), période quotidienne, hebdomadaire ou mensuelle avec jour de renouvellement personnalisable (gestion années bissextiles et transitions DST), sens du trafic (`Total`, `Descendant`, `Montant`), périmètre global physique ou interface spécifique, seuils personnalisables (`50 / 80 / 100 %` par défaut) et activation/désactivation des notifications.
- **Prévisions locales déterministes** (`BudgetEvaluationService`) : estimation de fin de période basée exclusivement sur la couverture réelle mesurée (jamais d'extrapolation aveugle si données insuffisantes, jamais d'assimilation des interruptions à zéro consommation) et indication explicite des données partielles.
- **Historique persistant** des seuils atteints, dépassements et renouvellements de période (conservé après suppression de budget et résistant aux redémarrages du collecteur).
- **Notifications natives multiplateformes** (`INotificationService`, `WindowsShellNotificationService` via `Shell_NotifyIconW` / `NIF_INFO` + `NIIF_RESPECT_QUIET_TIME` sans certificat payant, sans MSIX, sans modification du registre ni processus supplémentaire), exécutées directement par `octelyo-collector` même fenêtre principale fermée.
- Déduplication persistante par `(budget, période, seuil, limit_revision)` et regroupement anti-avalanche lorsqu'un dépassement franchit plusieurs seuils simultanément.
- **Widget bureau indépendant** (`DesktopWidgetWindow`, `WidgetViewModel`, `WidgetRateChartControl`, `DesktopShellCoordinator`), désactivé par défaut, réutilisant exclusivement l'IPC local sécurisé du collecteur unique (zéro second collecteur, zéro dépendance ETW), supportant la fermeture réelle de la fenêtre principale sans la maintenir en mémoire, le mode `--widget`, deux modes à chaud (**Compact** / **Graphique**), déplacement libre, position mémorisée multi-écrans avec récupération si écran déconnecté, « Toujours au premier plan », thèmes clair/sombre/système et 4 palettes.
- Intégration complète des budgets actifs sur le tableau de bord **Accueil**, paramètres **Notifications** (avec bouton de test) et **Widget bureau** dans **Paramètres → Général**.
- Documentation dédiée [docs/BUDGETS_AND_WIDGET.md](docs/BUDGETS_AND_WIDGET.md) et tests automatisés M5 (**90/90 tests** réussis).

### Corrigé
- Correction du test `StatisticsExportImportTests.ImporterPreventsMinuteDayOverlapCrossInterfaceDayOverlapAndReimportAfterArchive` (dépendant du fuseau horaire local sur runner natif ARM64 CI en UTC-8).
- Mise à jour des chaînes de version (`v0.5.0-alpha`), des avertissements obsolètes Avalonia 12 (`WindowDecorations`, `PlaceholderText`) et du libellé d'action budget (`Suspendre` / `Activer`).

### Non inclus / reporté
- Budgets par application : volontairement reportés jusqu'à qualification ETW élevée réelle (M4) afin de ne jamais présenter une estimation partielle comme une mesure exacte.
- Notifications natives Linux et macOS (repli honnête jusqu'à M9/M11).
- Finalisation des 13 langues complémentaires (M6).

## [0.4.0-alpha] - 2026-12-24 (Mission 4)

### Consolidé (revue technique v0.4.0-alpha)
- **ABI Windows ETW vérifiée contre le SDK `10.0.26100.0`** (`evntrace.h`, `evntcons.h`) : correction du décalage `+8` octets sur `EventRecordCallback` (`EVENT_TRACE_HEADER` 48 o, `EVENT_TRACE` 88 o, `TRACE_LOGFILE_HEADER` 280 o typé, `EVENT_TRACE_LOGFILEW` 448 o, `EventRecordCallback` à l'offset `424`), convention d'appel `CallingConvention.Winapi`, et test ABI automatisé.
- **Cycle de vie & diagnostics ETW** : détection de sortie inattendue de `ProcessTrace` y compris avec le code `0`, génération de cycle de vie contre les courses Stop/Start, protection contre l'arrêt d'une session étrangère (`allowReplaceExistingSession`), rétention du delegate callback jusqu'à fin de thread, filtrage loopback IPv4-mapped IPv6 (`::ffff:127.0.0.0/104`), compteurs non sensibles (`InvalidEventCount`, `UnrecognizedEventCount`, `DecodeErrorCount`, `TimestampFallbackCount`, `IgnoredControlEventCount`).
- **Résolution PID & classification VPN** : suppression du fallback de cache 15 s sur `OpenProcess` échoué (anti-réattribution sur réutilisation de PID), horloge monotone `Environment.TickCount64`, bornes mémoire explicites (`2048` PID, `1024` chemins), heuristique VPN exacte avec distinction `IsVpnUncertain`.
- **Agrégation & persistance fiable** : confirmation en deux phases (`DrainPendingBatch` → `ConfirmBatchPersisted` / `RequeueBatchAfterFailure`) conservant les lots en cas d'échec SQLite, héritage `IsPartial` pour les événements arrivant après une perte dans la même minute, instantanés de débits non destructifs multi-consommateurs sur horloge monotone, bornes mémoire explicites (`8192` lots, `1440` intervalles, `2048` apps débit, `4096` apps vues) et documentation de la future mutualisation dans `OctetLedger`.

### Ajouté
- Surveillance réseau par application désactivée par défaut (`IAppTrafficCollector`, `WindowsEtwAppTrafficCollector`) utilisant l'API native Windows ETW (`Microsoft-Windows-Kernel-Network`, TCP/UDP IPv4/IPv6) sans pilote noyau ni dépendance NuGet supplémentaire.
- Résolveur d'identité stable `ProcessIdentityResolver` (clé hachée non-PID, gestion de la réutilisation des PID via heure de démarrage, regroupement multiprocessus et MSIX/UWP, détection des processus VPN pour éviter le double comptage).
- Agrégateur en mémoire `AppTrafficAggregator` (aucune écriture SQLite par événement réseau, comptabilisation des pertes ETW et du trafic non identifié).
- Base SQLite dédiée `octelyo-apps.db` (`AppTrafficHistoryStore`, schéma v1 avec sauvegarde pré-migration, rétention 30 j minutes / 730 j jours / 90 j intervalles, préservation des applications désinstallées, masquage sans altération des totaux).
- Extraction locale des icônes exécutables (`AppIconService`) sans téléchargement réseau.
- Extensions IPC en liste blanche (`get_app_status`, `get_app_rates`) et exports CSV/JSON par application avec protection anti-formule et blocage du mode démonstration.
- Interface **Applications** complète (états explicites, synthèse multi-couches sans soustraction artificielle, graphique de tendance, recherche, tri, masquage, panneau de détails avec TCP/UDP et historique individuel) et mise à jour de la carte « Applications principales » de l'Accueil.
- Documentation dédiée [docs/APP_MONITORING.md](docs/APP_MONITORING.md).

### Corrigé (consolidation M3)
- `OctetLedgerHistoryImporter` : détection des chevauchements minute/jour dans les deux sens (dont ré-import après archivage), chevauchements de jours inter-interfaces, distinction doublons exacts vs conflits, validation numérique/null/orphelin, normalisation UTC `"O"`, compatibilité schémas v4/v5, empreinte SHA-256 WAL anti-mutation entre aperçu et import, protection des références actives (`long.MaxValue` sentinelle pour nouveaux adaptateurs historiques), noms de sauvegarde uniques (ms + GUID), vérification `PRAGMA integrity_check` et `PRAGMA foreign_key_check` **avant** `COMMIT`, et récupération sûre sans écrasement post-commit.
- `LocalIpcServer` : suivi complet des tâches clientes et flux actifs, fermeture propre des flux à l'arrêt, attente de terminaison avant libération de `SemaphoreSlim`/`CancellationTokenSource`, arrêt idempotent concurrent, zéro exception non observée, protection contre la suppression de liens symboliques Unix et documentation des risques Unix (M9/M11).
- Finitions UI ciblées : libellés On/Off localisés sur les interrupteurs modifiés, distinction explicite « Collecte autorisée » / « Collecteur actif », correction de la clé toast `Statistics.Export.Saved`, retrait du badge obsolète M4 et wrapping propre des bannières.

## [0.3.0-alpha] - 2026-12-24 (Mission 3)

### Ajouté
- Collecteur autonome continu (`octelyo-collector`) avec serveur IPC local durci (`LocalIpcServer`), verrou d'instance unique, journal borné (`collector.log`), rétention quotidienne automatique et reconnexion transparente à la réouverture de l'interface.
- Sécurité IPC Windows (`NamedPipeServerStreamAcl`) : ACL explicite utilisateur courant avec refus explicite `NetworkSid` et `AnonymousSid`, cadrage binaire borné à 256 Kio, liste blanche de commandes, délais d'attente, limite de connexions simultanées et zéro port TCP/UDP.
- Service de débits instantanés à horloge monotone (`LiveTrafficRateService`) réutilisable par le futur widget M5 (gestion des réinitialisations, veille/hibernation, déconnexions et distinction zéro vs indisponible).
- Service statistique unique (`TrafficStatisticsService`) alimentant l'Accueil, les Statistiques, les graphiques, le tableau détaillé et les exports (10 périodes dont plage personnalisée, granularité adaptative, comparaison période précédente, gestion des interruptions sans fabrication de données).
- Rendu graphique conscient des interruptions (`TrafficChartControl` coupe les courbes/aires et barres sur les intervalles manquants).
- Exports réels **CSV UTF-8 avec BOM** (protection contre l'injection de formules tableur) et **JSON** (métadonnées versionnées, unités explicites, refus d'exporter les données de démonstration).
- Import sûr d'historique OctetLedger (`OctetLedgerHistoryImporter`) sur copie/fixture : lecture seule, contrôle d'intégrité, prévisualisation des doublons et chevauchements ambigus, sauvegarde préalable et transaction atomique.
- Consentement réel au premier lancement (case présélectionnée dans la boîte de dialogue, zéro collecte avant confirmation) et bascule d'activation/désactivation dans Paramètres → Collecte préservant l'historique.
- Mode avancé d'inspection et sélection manuelle des interfaces réseau avec badges de classification et justifications d'exclusion.
- Préférences d'unités préparant M6 : Binaire (IEC : o/Kio/Mio/Gio/Tio), Décimal (SI : o/ko/Mo/Go/To) et débits en `bit/s`, `kbit/s`, `Mbit/s`, `Gbit/s`.
- Suite étendue à **70/70 tests** (tests IPC sécurité & ACL, cycle de vie collecteur, coexistence multi-instances, débits monotones, 10 périodes, années bissextiles, rétention, exports CSV/JSON, import OctetLedger, intégration Avalonia headless M3).

### Modifié
- Version applicative et collecteur portée à `0.3.0-alpha.1`.
- Carte KPI « Moteur local » de l'Accueil remplacée par « Total du mois » (les diagnostics moteur/schéma/chemins restent accessibles dans Paramètres).
- Suspension automatique du minuteur de rafraîchissement des débits lorsque la fenêtre est minimisée.
- Catalogues `en-US` et `fr-FR` enrichis et normalisés NFC pour l'ensemble du périmètre M3.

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
