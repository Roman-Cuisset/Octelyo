# Distribution Windows, mises à jour sécurisées et étude Microsoft Store — Octelyo (`0.9.0-beta.1`)

## 1. Artefacts Windows autonomes

Outillage libre utilisé : **WiX Toolset 6.0.2** (`dotnet tool`, MS-RL/Apache-2.0) et `Compress-Archive` PowerShell. Aucun certificat payant requis, aucun SDK .NET ni installation préalable d'OctetLedger requis côté utilisateur.

- `Octelyo-0.9.0-beta.1-win-x64.msi` — installateur par utilisateur (`%LOCALAPPDATA%\Programs\Octelyo`), raccourci menu Démarrer, raccourci bureau **désactivé par défaut**, arrêt propre des processus à la mise à niveau/désinstallation, suppression de l'entrée `HKCU\...\Run\OctelyoCollector` à la désinstallation, **conservation des données `%LOCALAPPDATA%\Octelyo` par défaut**.
- `Octelyo-0.9.0-beta.1-win-arm64.msi` — même installateur pour Windows ARM64 (compilation croisée depuis x64 ; qualification native ARM64 requise en M8/CI).
- `Octelyo-0.9.0-beta.1-win-x64.zip` — archive portable autonome.
- `Octelyo-0.9.0-beta.1-win-arm64.zip` — archive portable autonome ARM64.

> **SmartScreen et Smart App Control** : les exécutables bêta ne sont actuellement pas signés Authenticode (aucun certificat commercial payant imposé). Windows SmartScreen ou Smart App Control peut afficher un avertissement au premier lancement. Vérifiez toujours l'empreinte SHA-256 publiée avec les releases officielles ; **ne désactivez jamais les protections de sécurité de Windows**.

## 2. Démarrage automatique du collecteur

- Implémenté dans `Octelyo.Engine.AutoStartService` via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`OctelyoCollector`).
- Lance **exclusivement** `octelyo-collector.exe` (jamais la fenêtre principale `Octelyo.exe`).
- Aucun droit administrateur requis.
- Désactivé par défaut ; refusé tant que le consentement de collecte n'est pas accordé.
- Nettoyé automatiquement à la désinstallation MSI.

## 3. Mécanisme de mise à jour sécurisé (`UpdateService`)

- **État en `0.9.0-beta.1` (dépôt privé)** : explicitement **inactif** (`UpdateService.PrivateBuildPolicy.EnabledInDistribution = false`). Aucun jeton GitHub ni secret n'est embarqué dans le dépôt ou les binaires.
- Conçu et testé hors-ligne (`M7ConsolidationTests`) pour la future distribution publique (M8) :
  - Vérification périodique (24 h), activable avec consentement explicite.
  - Aucun téléchargement ni installation automatique.
  - Pré-versions désactivées par défaut.
  - Liste blanche stricte HTTPS (`github.com` / `objects.githubusercontent.com`).
  - Vérification **SHA-256** et taille exacte obligatoires.
  - Support de signature cryptographique **ECDSA P-256 (SHA-256)** des manifestes via clé publique SPKI embarquée (note : **ne remplace pas** une signature Authenticode Windows et ne supprime pas SmartScreen).
  - Respect du gestionnaire de paquets (une installation WinGet doit être mise à jour via WinGet).

## 4. Manifestes WinGet (brouillons locaux)

Les manifestes dans `packaging/winget/` (`RomanCuisset.Octelyo`) sont préparés localement avec les vraies empreintes SHA-256 des artefacts MSI générés et des commandes silencieuses MSI (`/qn /norestart`). Les URLs restent volontairement au format `<RELEASE_BASE_URL>` car le dépôt est encore privé et **aucune PR WinGet n'a été ouverte**.

## 5. Étude de faisabilité Microsoft Store / MSIX (sans coût)

| Critère | Constat |
|---|---|
| Compte développeur | Des comptes gratuits individuels Microsoft Store sont désormais possibles selon éligibilité régionale, sinon frais historiques ; **aucun compte créé ni soumis en M7**. |
| Signature MSIX | Microsoft Store resigne automatiquement les paquets soumis ; aucun certificat Authenticode payant requis pour le Store. |
| Collecteur indépendant | `octelyo-collector.exe` fonctionne en `runFullTrust` (desktop bridge). |
| Démarrage automatique | Dans MSIX, `HKCU\...\Run` est virtualisé : il faut déclarer `windows.startupTask` (contrôlé par l'utilisateur dans les Paramètres Windows). |
| Isolation des données | `%LOCALAPPDATA%\Octelyo` est redirigé vers le conteneur MSIX (`Packages\<PFN>\LocalCache\Local\Octelyo`), ce qui complique l'import/export direct et la coexistence avec les builds ZIP/MSI sans migration dédiée. |
| Verdict M7 | **Faisable techniquement mais reporté après M8 (`1.0.0`)** ; MSI + ZIP + WinGet restent le canal prioritaire pour `0.9.0-beta.1` et `1.0.0`. |

## 6. Protocole d'endurance 72 heures (M8)

Pour la qualification finale `1.0.0` (hors périmètre exécuté en M7) :
1. Installer `Octelyo-1.0.0-win-x64.msi` (et `win-arm64.msi` sur matériel ARM64 natif) dans un profil standard.
2. Activer la collecte + démarrage automatique + widget (optional) + 2 budgets informatifs.
3. Relever toutes les 6 h : mémoire privée/résidente/pic du collecteur, taille SQLite (`octelyo.db`, `octelyo-budgets.db`), CPU moyen, `PRAGMA integrity_check`, absence de ports TCP/UDP ouverts (`Get-NetTCPConnection`/`Get-NetUDPEndpoint`).
4. Inclure au moins : 1 cycle veille/reprise, 1 changement de réseau Wi-Fi/Ethernet, 1 activation/désactivation VPN (WireGuard/Tailscale/OpenVPN), 1 redémarrage explorer, 1 sauvegarde/restauration complète.
5. Critères d'acceptation : dérive mémoire < 5 Mio / 72 h, zéro corruption SQLite, zéro perte de collecte inexpliquée, zéro notification dupliquée.
