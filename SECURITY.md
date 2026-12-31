# Politique de sécurité — Octelyo

## Principes de sécurité appliqués (M1–M3)

- **Moindre privilège** : la collecte réseau standard fonctionne sans droits administrateur et sans pilote noyau personnalisé. La surveillance optionnelle par application (Windows ETW) reste désactivée par défaut ; si l'utilisateur l'active sans droits Administrateur ni appartenance au groupe `Performance Log Users`, Octelyo refuse proprement sans modifier les groupes ou politiques système.
- **Aucune transmission réseau** : aucune télémétrie, aucune analytique, aucun rapport de plantage automatique, aucun appel serveur.
- **Isolation locale** : base SQLite, paramètres, journaux et verrou de processus strictement confinés au dossier utilisateur d'Octelyo.
- **IPC local durci (implémenté et testé en M3)** :
  - **Windows** : Named Pipe nommé via hachage SHA-256 du dossier utilisateur, `PipeSecurity` explicite autorisant uniquement le SID de l'utilisateur courant et refusant explicitement `NetworkSid` et `AnonymousSid`, vérification client `PipeOptions.CurrentUserOnly`.
  - **Linux/macOS** : Unix Domain Socket dans un répertoire utilisateur `0700` (socket `0600`). Les risques liés aux liens symboliques, à la propriété du répertoire parent, à la suppression de sockets obsolètes et à l'isolation des utilisateurs (`SO_PEERCRED`/`LOCAL_PEERCRED`) sont documentés dans `LocalIpcTransport.cs` ; la qualification native reste planifiée pour M9/M11.
  - **Cycle de vie** : tâches clientes suivies, fermeture propre des flux, attente de drainage avant libération des sémaphores, arrêt idempotent et aucune exception non observée.
  - **Protocole** : préfixe de longueur 4 octets, plafond strict **256 Kio**, validation JSON stricte, vérification de version de protocole, liste blanche de commandes (zéro exécution arbitraire), délais d'attente, limite de connexions simultanées.
  - **Zéro port réseau** : vérifié en exécution réelle Windows (`TCP = 0`, `UDP = 0`).
- **Protection des exports CSV** : neutralisation des préfixes de formules tableur (`=`, `+`, `-`, `@`, `\t`, `\r`, `\n`).
- **Protection des données** : une base corrompue n'est jamais supprimée automatiquement ; l'import OctetLedger ouvre la source en lecture seule, sauvegarde `octelyo.db` et s'exécute en transaction atomique.
- **Builds reproductibles** : `Deterministic=true`, `ContinuousIntegrationBuild=true` en CI, `NuGetAuditMode=all`, `TreatWarningsAsErrors=true`.
- **Absence de secrets** : aucun jeton, certificat ou clé privée dans le dépôt.
- **Signature de code** : aucun certificat payant obligatoire ; le projet reste auditable et compilable depuis les sources.

## Signalement d'une vulnérabilité

Signalez toute vulnérabilité de manière responsable directement au mainteneur du projet (`Roman-Cuisset`, via `rcuisset69@gmail.com` ou signalement privé de sécurité GitHub) sans publier d'exploit public ni de données personnelles réseau.

## Versions prises en charge

Seule la branche `main` (`1.0.0-rc.3`, qualification finale Windows) est actuellement maintenue. La version stable `1.0.0` n'est pas encore publiée. Aucune clé privée, aucun jeton GitHub ni secret n'est embarqué dans les binaires ou le code. Le mécanisme de mise à jour (`UpdateService`) reste explicitement inactif dans les builds en qualification.
