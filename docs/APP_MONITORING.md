# Surveillance réseau par application — Octelyo (M4)

Ce document consigne l'évaluation technique, le choix d'architecture, les privilèges requis, les limites VPN et la politique de rétention de la surveillance réseau par application introduite dans **Octelyo `0.4.0-alpha`**.

## 1. Étude comparative des mécanismes natifs Windows

| Mécanisme | TCP | UDP | IPv4/IPv6 | Privilèges requis | x64 / ARM64 | Pilote noyau | Confidentialité | Verdict |
|---|---|---|---|---|---|---|---|---|
| **ETW `Microsoft-Windows-Kernel-Network`** (`{7dd42a49-5329-4832-8dfd-43d979153a88}`) | Oui | Oui | Oui | Administrateur ou groupe `Performance Log Users` (`S-1-5-32-559`) | Oui (P/Invoke natif, zéro NuGet) | Non | Excellente si seules `PID` + `size` sont lues | **Retenu** |
| `GetPerTcpConnectionEStats` | Oui | **Non** | Oui | Administrateur pour activer | Oui | Non | Bonne | Rejeté (aveugle à UDP/QUIC/DNS/WebRTC et aux connexions courtes) |
| Compteurs `Process IO Bytes` | Mélangé (disque + pipes + réseau) | Mélangé | N/A | Non | Oui | Non | Bonne | Rejeté (non spécifique au réseau) |
| WFP Callout Driver | Oui | Oui | Oui | Administrateur + pilote signé | Oui | **Oui** | Variable | Rejeté (contrainte absolue : aucun pilote noyau) |
| Npcap / WinDivert | Oui | Oui | Oui | Administrateur + pilote tiers | Variable | **Oui** | Risque contenu | Rejeté (pilote noyau et dépendance externe) |
| SRUM (`SRUDB.dat`) | Oui | Oui | Oui | SYSTEM / Administrateur | Oui | Non | Moyenne | Rejeté (verrouillage ESE, granularité horaire, accès restreint) |

## 2. Solution retenue : ETW natif sans dépendance tierce

- Implémentation : `src/Octelyo.Engine/WindowsEtwAppTrafficCollector.cs`.
- Aucune dépendance NuGet ajoutée (pas de `TraceEvent`), aucun pilote noyau, aucune modification automatique des groupes Windows ni des politiques de sécurité.
- Session ETW privée nommée par dossier de données : `Octelyo-PerApp-<hash>`.
- Événements lus (confirmés via `wevtutil gp Microsoft-Windows-Kernel-Network` sur Windows 11 26H2) :
  - TCPv4 : `10` (Send), `11` (Recv)
  - TCPv6 : `26` (Send), `27` (Recv)
  - UDPv4 : `42` (Send), `43` (Recv)
  - UDPv6 : `58` (Send), `59` (Recv)
  - Les événements `Connect`, `Disconnect`, `Retransmit`, `Accept`, `Fail` sont explicitement ignorés afin de ne pas compter deux fois les retransmissions TCP.
- Vérification loopback **éphémère en mémoire** : aucune adresse IP, aucun port, aucune URL, aucune requête DNS, aucun contenu de paquet et aucune ligne de commande n'est jamais copiée, journalisée ni stockée.
- Sous Linux et macOS : `UnsupportedPlatformAppTrafficCollector` renvoie explicitement `Unavailable` (collecteurs natifs planifiés en M9/M11).

## 3. Privilèges requis et comportement sans élévation

Sur un compte Windows standard (niveau moyen, non membre de `Performance Log Users`), `StartTraceW` renvoie **`ERROR_ACCESS_DENIED (5)`**.

Dans ce cas, Octelyo :
1. **Ne modifie jamais** les groupes locaux Windows ni les politiques de sécurité.
2. Passe proprement à l'état `AppMonitoringState.InsufficientPrivileges`.
3. N'ouvre aucune boucle de réessai et ne consomme aucun CPU en arrière-plan.
4. Affiche clairement la limite dans la page Applications et dans Paramètres → Collecte.
5. Laisse la surveillance globale par interface (`OctetLedger.Core`) fonctionner normalement sans privilèges élevés.

Pour activer la capture réelle sous Windows, l'utilisateur peut volontairement :
- exécuter le collecteur avec un jeton Administrateur, **ou**
- s'ajouter manuellement au groupe local `Performance Log Users` (`Utilisateurs du journal de performances`), puis ouvrir une nouvelle session.

## 4. Exactitude et séparation des couches de mesure

Quatre notions distinctes ne sont **jamais** mélangées ni soustraites artificiellement :

1. **Trafic physique global** (`octelyo.db` via `OctetLedger.Core`) : compteurs carte réseau `GetIPStatistics()`. Inclut en-têtes IP/TCP/UDP/Ethernet, trafic LAN et surcoût d'encapsulation VPN.
2. **Trafic applicatif attribué hors VPN** (`octelyo-apps.db`) : octets applicatifs TCP/UDP IPv4/IPv6 attribués à un processus identifié hors processus tunnel VPN. C'est le **dénominateur exclusif** de la colonne « Part % ».
3. **Trafic des processus tunnel VPN** (`tailscaled.exe`, `wireguard.exe`, `openvpn.exe`, etc.) : affiché **séparément** afin d'éviter le double comptage entre trafic applicatif original et trafic encapsulé.
4. **Trafic non identifié / intervalles partiels** : processus courts terminés avant `OpenProcess`, accès refusé ou pertes de tampons/événements ETW (`EventsLost` / `LogBuffersLost`). Aucune répartition n'est inventée.

## 5. Stockage isolé et politique de rétention

- Base dédiée : `%LOCALAPPDATA%\Octelyo\octelyo-apps.db` (`application_id = 0x4F435441`, `user_version = 1`).
- **Pourquoi séparée de `octelyo.db` ?** `TrafficDatabaseSchema.Validate` dans `OctetLedger.Core` v0.12.0 rejette strictement toute table inconnue dans `octelyo.db`. Conserver une base sœur évite toute duplication ou modification du sous-module.
- Agrégation en mémoire (`AppTrafficAggregator`) avant écriture par lots toutes les minutes (jamais d'écriture SQLite par événement réseau).
- Politique de rétention par défaut :
  - Détail à la minute (`app_traffic_minute`) : **30 jours** (archivé en transaction vers `app_traffic_day`).
  - Agrégats quotidiens (`app_traffic_day`) : **730 jours** (2 ans).
  - Journaux de qualité (`app_monitoring_interval`) : **90 jours**.
- Les applications désinstallées restent conservées dans `app_identity` afin de préserver l'intégrité historique.
- Masquer une application (`is_hidden = 1`) la retire uniquement de l'affichage sans jamais modifier les totaux historiques.
