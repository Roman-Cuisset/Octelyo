# Procédures de qualification M8 — Octelyo `1.0.0-rc.1`

Ce document regroupe les procédures reproductibles, **réversibles** et **sans modification automatique du système** pour clôturer les qualifications Windows M8.

---

## 1. Surveillance par application (ETW) — Procédure réversible

### Droits réellement requis par Windows
`Microsoft-Windows-Kernel-Network` (`{7dd42a49-5329-4832-8dfd-43d979153a88}`) exige soit :
- un processus élevé (Administrateur), soit
- l'appartenance du compte utilisateur au groupe local **`Performance Log Users`** (en français : **`Utilisateurs des journaux de performances`**).

Sur un compte standard (ou compte Administrateur filtré par UAC sans élévation), `StartTraceW` retourne `ERROR_ACCESS_DENIED (5)`. Octelyo ne modifie jamais les groupes Windows automatiquement et bascule proprement vers l'état `InsufficientPrivileges` avec **0 % CPU** et sans impacter la collecte globale.

### Option A — Test ponctuel élevé (recommandé pour test court, 0 modification persistante)
1. Fermer Octelyo (ou mettre en pause la collecte globale si un test isolé est souhaité).
2. Depuis un terminal PowerShell **ouvert manuellement en tant qu'administrateur**, lancer le collecteur **uniquement** sur un répertoire de qualification **isolé** (ne jamais exécuter l'interface graphique en administrateur) :
   ```powershell
   $testDir = "$env:LOCALAPPDATA\Octelyo-ETW-Qual"
   & "$env:LOCALAPPDATA\Programs\Octelyo\octelyo-collector.exe" --interval 10 --data-dir $testDir
   ```
   (Avec `PerAppMonitoringEnabled: true` et `CollectionConsentGranted: true` dans `$testDir\settings.json`.)
3. Générer un trafic TCP/UDP IPv4/IPv6 contrôlé (navigation, téléchargement, DNS/UDP normal), vérifier l'état IPC `get_app_status` et `get_app_rates`, la réutilisation de PID, l'arrêt/redémarrage d'un processus, le VPN actif et les pertes ETW éventuelles.
4. Arrêter le collecteur (`Ctrl+C`) et supprimer `$testDir` après archivage des métriques anonymisées.

### Option B — Groupe local `Performance Log Users` (uniquement sur autorisation explicite)
- **Ajout (PowerShell administrateur, manuel)** :
  ```powershell
  Add-LocalGroupMember -Group "Utilisateurs des journaux de performances" -Member $env:USERNAME
  ```
  (Sur Windows anglais : `"Performance Log Users"`.)
  Nécessite une reconnexion de session Windows pour prendre effet dans le jeton utilisateur.
- **Annulation complète (réversible)** :
  ```powershell
  Remove-LocalGroupMember -Group "Utilisateurs des journaux de performances" -Member $env:USERNAME
  ```
- **Différences x64 / ARM64** : la même ABI ETW `EVENT_TRACE_LOGFILEW` (448 octets, `EventRecordCallback` à l'offset `424`) est vérifiée par les tests automatisés sur les runners natifs Windows x64 et Windows 11 ARM64 CI. Les essais ETW interactifs réels doivent être exécutés séparément sur matériel ARM64 si disponible.

### Garanties de confidentialité
- Seuls le `PID`, la `size` et le test éphémère loopback (`127.0.0.0/8`, `::1`, `::ffff:127.0.0.0/104`) sont lus.
- Jamais d'URL, requête DNS, IP distante, port, contenu réseau ni ligne de commande privée.

---

## 2. Qualification VPN et compteurs réseau (OctetLedger.Core v0.13.0)

Interfaces détectées sur la machine de qualification (à l'état initial) :
- `Wi-Fi` (Intel Wireless-AC 9560 160MHz) — active
- `Tailscale` (Tailscale Tunnel) — active
- `vEthernet (Default Switch)` (Hyper-V) — active
- `vEthernet (WSL (Hyper-V firewall))` (Hyper-V) — active
- `Ethernet` (Realtek PCIe GbE) — déconnectée

Matrice à valider pendant l'endurance (sans modification automatique des VPN) :
| Scénario | Référence attendue | Observation |
|---|---|---|
| Wi-Fi seul (téléchargement connu) | Compteur physique ≈ charge utile + surcoût protocoles | À relever |
| Wi-Fi + Tailscale actif | `Tailscale` classé VPN et exclu du total physique par défaut (zéro double comptage) | À relever |
| Tailscale avec Exit Node | Total physique ≈ trafic chiffré Wi-Fi seul | À relever |
| WireGuard actif (si activé manuellement) | Tunnel WireGuard exclu du total physique par défaut | À relever |
| OpenVPN (si disponible) | Non testé si absent | N/A |
| Hyper-V / WSL (`vEthernet`) | Classé virtuel/exclu par défaut | À relever |
| Veille / reprise + reconnexion réseau | Zéro pic anormal, delta propre | À relever |
| Coexistence OctetLedger v0.13.0 actif | Bases, verrous et IPC strictement isolés | À relever |

---

## 3. Rotation, conservation et révocation des clés `UpdateService` (ECDSA P-256)

> **Important** : la politique active dans `1.0.0-rc.1` reste `EnabledInDistribution = false` (dépôt privé). **Aucune clé de production n'a été générée ni embarquée.**

### Génération (hors dépôt, sur poste sécurisé du propriétaire)
```powershell
$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$pubSpki = [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())
$privPkcs8 = $ecdsa.ExportPkcs8PrivateKey() # À chiffrer hors-ligne (gestionnaire de secrets / coffre matériel)
```
- **Clé privée** : conservée **exclusivement hors Git, hors CI publique non protégée et hors artefacts**. Idéalement stockée dans un coffre matériel ou GitHub Environment secret chiffré avec approbation manuelle.
- **Clé publique SPKI (Base64)** : seule valeur intégrée dans `UpdatePolicy.PublicKeySpkiBase64` au moment de l'ouverture publique.
- **Rappel** : la signature ECDSA P-256 du manifeste garantit l'intégrité/authenticité du manifeste JSON pour `UpdateService` ; **elle ne remplace pas** une signature Windows Authenticode et ne supprime pas les avertissements SmartScreen / Smart App Control.

### Signature d'un manifeste de release
Signer exactement les octets UTF-8 bruts de `update-manifest.json` avec SHA-256 et le format `IeeeP1363FixedFieldConcatenation`.

### Rotation et révocation
1. Publier une release transitoire contenant à la fois l'ancienne et la nouvelle clé publique (ou rotation planifiée avant expiration).
2. En cas de compromission : désactiver le manifeste compromis, publier une release signée par une clé de secours ou diffuser via WinGet/GitHub Releases avec nouvelle clé publique et avis de sécurité + SHA-256.
3. Les mises à jour installées via **WinGet** doivent être gérées par WinGet (`PackageManagerSource = "winget"`).

---

## 4. Notifications natives Windows — Scénarios de qualification

Tester sur **budget de qualification temporaire** (ne jamais altérer les budgets personnels) :
1. Fenêtre principale ouverte.
2. Fenêtre principale fermée (collecteur seul actif).
3. Widget seul affiché.
4. Plusieurs seuils franchis successivement (`50 / 80 / 100 %`).
5. Renouvellement de période.
6. Redémarrage du collecteur (vérifier absence de doublon).
7. Redémarrage d'`explorer.exe`.
8. Mode *Ne pas déranger* actif (`NIIF_RESPECT_QUIET_TIME`).
9. Notifications Windows désactivées.
10. Résultat indéterminé après `Shell_NotifyIconW` (`Unknown`, zéro renvoi automatique anti-doublon).

> Une notification acceptée par Windows (`AcceptedBySystem`) ne garantit pas qu'elle a été lue par l'utilisateur.

---

## 5. SmartScreen et Smart App Control

Les binaires Windows de `1.0.0-rc.1` ne sont pas signés Authenticode (aucun certificat commercial payant imposé).
- Windows SmartScreen ou Smart App Control peut afficher un avertissement au premier lancement.
- Recommander aux utilisateurs de vérifier l'empreinte **SHA-256** publiée avec la release.
- **Ne jamais demander** de désactiver SmartScreen, Smart App Control ou Windows Defender.
