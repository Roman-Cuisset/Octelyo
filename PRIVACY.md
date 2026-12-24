# Politique de confidentialité — Octelyo

**Octelyo** est conçu pour fonctionner **entièrement en local**, sans collecte externe ni service cloud.

## Données collectées localement

- **Compteurs réseau** (via `OctetLedger.Core`) : identifiant d'interface, nom, description pilote, type, horodatage UTC, octets reçus et envoyés (deltas).
- **Surveillance par application (optionnelle, désactivée par défaut)** : identité stable hachée, nom affiché, nom d'exécutable (et chemin local pour l'extraction locale d'icône sans appel réseau), éditeur local, catégorie, direction, protocole (TCP/UDP) et volumes d'octets agrégés à la minute. Aucun argument de ligne de commande, aucune URL, aucun domaine DNS, aucune adresse IP distante (contrôle loopback éphémère en mémoire uniquement) et aucun contenu de paquet ne sont conservés.
- **Paramètres** : langue, format régional, thème, palette d'accentuation et préférences d'affichage stockés localement dans `settings.json`.

## Absence de transmission externe

- Aucune télémétrie.
- Aucune publicité.
- Aucun compte ni inscription.
- Aucun abonnement.
- Aucune dépendance à un service cloud.
- **Vérification facultative des mises à jour** : lorsqu'elle sera activée dans les builds publics (M8), elle constituera une connexion réseau HTTPS distincte et désactivable, sans transmission de l'historique utilisateur. Dans les builds privés `0.9.0-beta.1`, elle demeure explicitement inactive.

## Emplacement des données

- **Windows** : `%LOCALAPPDATA%\Octelyo`
- **Linux** : `$XDG_DATA_HOME/Octelyo` (repli `~/.local/share/Octelyo`)
- **macOS** : `~/Library/Application Support/Octelyo`

Octelyo n'ouvre ni ne modifie jamais automatiquement `%LOCALAPPDATA%\OctetLedger\octetledger.db`. Un import optionnel n'est exécuté que sur une copie/fixture explicitement sélectionnée par l'utilisateur, ouverte en lecture seule.

## Consentement

Aucune collecte continue ne démarre avant confirmation explicite de l'utilisateur. Désactiver la collecte arrête le collecteur tout en conservant les données historiques déjà enregistrées.
