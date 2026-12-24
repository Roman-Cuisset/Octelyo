# Politique de sécurité — Octelyo

## Principes de sécurité appliqués dès M1

- **Moindre privilège** : la collecte réseau standard fonctionne sans droits administrateur et sans pilote noyau personnalisé.
- **Aucune transmission réseau** : aucune télémétrie, aucune analytique, aucun rapport de plantage automatique, aucun appel serveur.
- **Isolation locale** : base SQLite, paramètres, journaux et verrou de processus strictement confinés au dossier utilisateur d'Octelyo.
- **IPC local sécurisé (contrat M3)** : l'interface `IIpcTransport` impose un canal local restreint à l'utilisateur courant (Named Pipe avec ACL Windows / Unix Domain Socket dans un répertoire `0700` sous Linux et macOS).
- **Builds reproductibles** : `Deterministic=true`, `ContinuousIntegrationBuild=true` en CI, `NuGetAuditMode=all`, `TreatWarningsAsErrors=true`.
- **Absence de secrets** : aucun jeton, certificat ou clé privée dans le dépôt.
- **Signature de code** : aucun certificat payant obligatoire ; le projet reste auditable et compilable depuis les sources.

## Signalement d'une vulnérabilité

Le dépôt étant actuellement privé, signalez toute vulnérabilité directement au propriétaire du projet (`Roman-Cuisset`) sans publier d'exploit public ni de données personnelles réseau.

## Versions prises en charge

Seule la branche de développement `main` (`0.1.0-alpha`) est active.
