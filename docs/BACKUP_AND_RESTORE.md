# Sauvegardes, restauration, exports et diagnostics — Octelyo (M6)

Ce document décrit le format des sauvegardes complètes, les garanties d'intégrité, le protocole de restauration sécurisée, la politique de conservation et les diagnostics locaux introduits dans **Octelyo `0.6.0-alpha`**.

## 1. Format de sauvegarde portable (`octelyo-backup-*.zip`)

- Conteneur ZIP versionné contenant un fichier `manifest.json` à la racine et uniquement les fichiers légitimes présents :
  - `octelyo.db` (historique global, `application_id = 0x4F4C4447`)
  - `octelyo-apps.db` (historique par application, `application_id = 0x4F435441`)
  - `octelyo-budgets.db` (budgets, historique des seuils et file de notifications, `application_id = 0x4F435442`)
  - `settings.json` (préférences d'interface, langue, thèmes, widget, conservation, collecte)
- **Exclus systématiquement** : verrous actifs (`.lock`), fichiers temporaires (`.tmp`), caches reconstructibles, journaux (`collector.log`), données OctetLedger et données d'autres utilisateurs.
- **Cohérence WAL** : chaque base SQLite est copiée via l'API de sauvegarde en ligne SQLite (`BackupDatabase`), jamais par copie naïve de fichier actif.
- **Écriture atomique** : l'archive est écrite dans un fichier temporaire, vérifiée intégralement (format, manifeste, tailles, SHA-256, identité et `PRAGMA integrity_check`), puis déplacée atomiquement vers sa destination finale.

### Manifeste (`manifest.json`)
- `formatVersion` : version du format de sauvegarde (`1`)
- `product` : `"Octelyo"`
- `productVersion` : version applicative (ex. `0.6.0-alpha.1`)
- `createdUtc` : horodatage UTC ISO-8601
- `isAutomatic` : `true` pour les sauvegardes hebdomadaires automatiques
- `integrityNote` : précise explicitement que **SHA-256 vérifie l'intégrité des fichiers face à la corruption, mais ne constitue pas une preuve d'authenticité cryptographique**
- `files[]` : nom, taille en octets, empreinte SHA-256 hexadécimale, `applicationId` et `schemaVersion` pour les bases SQLite.

## 2. Sauvegardes hebdomadaires automatiques

- **Désactivées par défaut**.
- Lorsqu'activées, exécutées par le collecteur local (sans nouveau processus permanent ni cloud) au maximum une fois tous les 7 jours (`AutoBackupLastUtc` persisté).
- Emplacement personnalisable dans **Paramètres → Données**.
- **Rotation** : conserve les **5 dernières** sauvegardes automatiques (`octelyo-auto-backup-*.zip`). Les sauvegardes manuelles ne sont **jamais** supprimées par la rotation. Une ancienne sauvegarde valide n'est supprimée qu'après validation complète de la nouvelle.

## 3. Restauration sécurisée et récupération après interruption

Protections avant toute modification des données actives :
1. Refus des liens symboliques et points de réanalyse.
2. Rejet des archives corrompues, entrées inattendues, doublons, chemins absolus / traversées de répertoires (`..`), et archives dépassant les limites de taille (`512 Mio` / fichier, `1 Gio` total, `16` entrées).
3. Vérification exacte du `formatVersion` (refus des versions futures incompatibles), du produit (`Octelyo`), des tailles et des empreintes SHA-256.
4. Vérification de l'identité (`application_id`), du `user_version`, de `PRAGMA integrity_check` et de `PRAGMA foreign_key_check` sur chaque base extraite.
5. Vérification de l'espace disque disponible.
6. Création d'une sauvegarde de sécurité préalable de l'état courant (`octelyo-pre-restore-*.zip`).
7. Journalisation dans `restore-journal.json` avant permutation des fichiers (incluant fichiers `-wal` / `-shm`). En cas d'échec, retour automatique à l'état initial. En cas de plantage entre deux remplacements, `RecoverInterruptedRestoreIfPresent()` permet de restaurer la sauvegarde de sécurité.

Hygiène post-restauration :
- Réinitialisation des références de compteurs `adapter_state` à la sentinelle `long.MaxValue` (préserve les clés étrangères tout en empêchant tout double comptage ou pic artificiel au prochain relevé).
- Expiration des notifications budgétaires encore en attente (`suppressed_after_restore`) pour éviter les alertes obsolètes.
- Respect de l'état courant de consentement à la collecte.

## 4. Politique de conservation

- **Données globales** (`octelyo.db`) : historique agrégé journalier conservé indéfiniment par défaut ; détail minute conservé selon `RetentionRawDays` (`90` jours par défaut).
- **Données par application** (`octelyo-apps.db`) : configurables dans **Paramètres → Données** (`AppRetentionRawDays` défaut `30`, `AppRetentionDailyDays` défaut `730`, `AppRetentionIntervalDays` défaut `90`). Les applications désinstallées conservent leur historique passé. Toute réduction entraînant une suppression irréversible exige une confirmation explicite.

## 5. Exports et diagnostics locaux

- Exports CSV UTF-8 avec BOM protégés contre l'injection de formules tableur (`=`, `+`, `-`, `@`, `\t`, `\r`, `\n`) et exports JSON versionnés :
  - Statistiques globales (page **Statistiques**).
  - Trafic par application (page **Applications**).
  - Définitions et historique des budgets (**Paramètres → Données**).
- **Diagnostics locaux anonymisés** : aperçu obligatoire disponible avant export JSON. Exclut noms d'utilisateur, chemins personnels, adresses IP, noms de réseaux/interfaces personnalisés et historique détaillé de trafic. Aucun envoi automatique.
