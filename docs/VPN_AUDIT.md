# Audit VPN et prévention du double comptage

Ce document consigne l'analyse complète du comportement d'`OctetLedger.Core` v0.12.0 (`a103e571b1196e56289b796b7c23a95ff6041cd2`) face aux interfaces virtuelles, VPN et scénarios multi-interfaces.

## Distinction fondamentale : trois niveaux de trafic

1. **Trafic physique** : compteurs de la carte réseau matérielle (Wi-Fi / Ethernet) reportés par le système d'exploitation via `GetIPStatistics()` (IPv4 + IPv6). Inclut **tout** ce qui traverse cette carte : trafic Internet direct, trafic chiffré encapsulé par un VPN (en-têtes inclus) et trafic réseau local (LAN / NAS / imprimante).
2. **Trafic logique / virtuel** : compteurs d'une interface virtuelle (WireGuard, Tailscale, OpenVPN, Hyper-V vEthernet, WSL, VMware, VirtualBox, etc.). Représente généralement un **sous-ensemble** du trafic déjà comptabilisé sur l'interface physique sous-jacente (ou du trafic interne hôte ↔ VM).
3. **Trafic effectivement comptabilisé** :
   - **À la collecte** (`TrafficStore.CollectCurrent`) : **toutes** les interfaces actives (`Status == "Up"`) sauf `Loopback` sont enregistrées séparément dans `traffic_minute`. *Attention : les totaux `CollectionResult.BytesReceived/BytesSent` additionnent toutes les interfaces observées et ne doivent donc jamais être affichés comme « trafic Internet total ».*
   - **Dans les rapports par défaut** (`TrafficReport.SelectInterface`) : seules les interfaces classées physiques (`IsLikelyPhysical == true`) sont retenues, **en lignes séparées**, afin d'éviter le double comptage. Les interfaces virtuelles restent accessibles uniquement sur sélection explicite (`--interface` ou vue « toutes les interfaces »).

## Matrice des scénarios vérifiés

| Scénario | Comportement d'`OctetLedger.Core` v0.12.0 | Type de vérification |
|---|---|---|
| Ethernet physique | Inclus par défaut | Synthétique + lecture réelle (adaptateur déconnecté sur l'hôte) |
| Wi-Fi physique | Inclus par défaut | Synthétique + **lecture réelle** (`Intel(R) Wireless-AC 9560 160MHz`, `Up`) |
| WireGuard | Exclu par défaut (`Tunnel` / marqueur `WireGuard`) | Synthétique |
| Tailscale | Exclu par défaut (`53` / marqueur `Tailscale`) | Synthétique + **lecture réelle** (`Tailscale Tunnel`, `Up`) |
| OpenVPN (TAP / DCO) | Exclu par défaut (marqueurs `TAP`, `OpenVPN`) | Synthétique |
| Hyper-V (`vEthernet`) | Exclu par défaut (`Hyper-V`, `vEthernet`) | Synthétique + **lecture réelle** (`Default Switch` et `WSL`, `Up`) |
| Loopback | Exclu dès la collecte ET des rapports | Synthétique + lecture réelle |
| Doublons de filtres Windows (`-Npcap`, `-QoS`, `-WFP`, etc.) | Repliés vers la carte de base si présente | Synthétique + lecture réelle (présence de filtres Npcap/WFP/QoS sur l'hôte) |
| VPN tunnel complet | Seule la carte physique est comptée par défaut (pas de double comptage) | Synthétique |
| VPN split tunneling | Seule la carte physique est comptée par défaut (inclut tunnel + direct) | Synthétique |
| VPN imbriqués (Wi-Fi → OpenVPN → WireGuard) | Seule la carte physique est comptée par défaut | Synthétique |
| Connexions physiques simultanées (Wi-Fi + Ethernet) | Lignes séparées (jamais fusionnées) ; `SelectPrimary` choisit la plus active | Synthétique |
| Activation / désactivation VPN pendant la collecte | Pas de soustraction inter-interfaces ; baselines indépendantes | Synthétique |
| Changement d'interface physique pendant la collecte | `TrafficRateCalculator.Calculate` lève `ArgumentException` si ID différents ; historiques préservés | Synthétique |
| Réinitialisation des compteurs | Écart négatif détecté → interruption `counter_reset` enregistrée, delta = 0 | Synthétique |
| Trafic local (LAN) vs Internet | **Non séparables** via les seuls compteurs d'interface | Limite documentée |

## Anomalie / limite réelle détectée à l'audit

1. **Frontière alphanumérique sous Unix (`tailscale0`, `wg0`, `openvpn0`)** : `NetworkInterfaceSelector.ContainsMarker` exige des délimiteurs non alphanumériques avant et après chaque marqueur. Si un pilote Linux/macOS déclare un type `Ethernet` avec `Description == Name == "tailscale0"`, le moteur v0.12.0 le classe comme physique. Sous Windows, Tailscale renvoie le type `53` (`Tunnel`), donc il est correctement exclu aujourd'hui. Un test dédié dans `VpnAndDoubleCountingTests` documente ce point pour la future évolution moteur (M9/M11).
2. **`CollectionResult` agrégé** : la valeur de retour de `TrafficStore.CollectCurrent` somme les deltas de toutes les interfaces actives (physiques + VPN + Hyper-V). `Octelyo.Abstractions` nomme explicitement ces champs `RawBytesReceivedAcrossAllObserved` et `RawBytesSentAcrossAllObserved` pour empêcher toute mauvaise interprétation dans l'UI.
3. **Qualification réelle VPN M3/M4** : sonde lecture seule exécutée sur la machine hôte Windows 11 (`Wi-Fi` physique `Up`, `Tailscale Tunnel` `Up` correctement exclu, `vEthernet (Default Switch)` et `vEthernet (WSL)` `Up` correctement exclus, `Ethernet` déconnecté). Aucune configuration VPN existante n'a été modifiée. En M4, les processus VPN connus (`tailscaled.exe`, `wireguard.exe`, `openvpn.exe`, etc.) sont également séparés du trafic applicatif attribué dans `octelyo-apps.db`. Les tests de trafic contrôlé sous WireGuard, OpenVPN et Tailscale actif restent documentés à exécuter manuellement lorsque ces tunnels sont actifs et les privilèges ETW disponibles.

## Limites physiques de mesure (transparentes pour l'utilisateur)

- Les compteurs d'interface OS ne distinguent pas le trafic chiffré VPN du trafic en clair.
- Le surcoût d'encapsulation VPN (en-têtes WireGuard/OpenVPN/IPsec) est inclus dans les compteurs de la carte physique.
- Le trafic LAN (partages locaux, imprimantes, multicast) n'est pas séparé du trafic Internet.
- Octelyo n'invente jamais de répartition estimée lorsque la mesure exacte est impossible.
