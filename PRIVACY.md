# Politique de confidentialité — Octelyo

**Octelyo** est conçu pour fonctionner **entièrement en local**, sans collecte externe ni service cloud.

## Données collectées localement

- **Compteurs réseau** (via `OctetLedger.Core`) : identifiant d'interface, nom, description pilote, type, horodatage UTC, octets reçus et envoyés (deltas).
- **Aucun contenu inspecté** : Octelyo ne capture pas le contenu des paquets, les sites visités, les requêtes DNS ou les adresses IP distantes.
- **Paramètres** : langue, format régional, thème, palette d'accentuation et préférences d'affichage stockés localement dans `settings.json`.

## Absence de transmission externe

- Aucune télémétrie.
- Aucune publicité.
- Aucun compte ni inscription.
- Aucun abonnement.
- Aucune dépendance à un service cloud.

## Emplacement des données

- **Windows** : `%LOCALAPPDATA%\Octelyo`
- **Linux** : `$XDG_DATA_HOME/Octelyo` (repli `~/.local/share/Octelyo`)
- **macOS** : `~/Library/Application Support/Octelyo`

Octelyo ne lit pas et ne modifie pas la base de données `%LOCALAPPDATA%\OctetLedger\octetledger.db`.
