# AGENTS.md — Instructions pour agents IA sur Octelyo

## Contexte du dépôt

- **Produit** : Octelyo (`0.9.0-beta.1`), moniteur réseau local grand public (Windows prioritaire ; Linux et macOS planifiés M9–M12).
- **Licence** : GNU GPL v3.0.
- **Moteur commun** : `deps/octet-ledger` (sous-module Git verrouillé sur le tag `v0.13.0`, commit `0670772ed9b70cbbe076fef65366a7efd21f3bc3`, licence MIT).

## Règles impératives

1. **Ne jamais modifier** le tag/release/artefacts d'OctetLedger `v0.13.0` ni pousser vers `Roman-Cuisset/octet-ledger` sans autorisation explicite.
2. **Ne jamais partager** une base SQLite active entre Octelyo et OctetLedger (`%LOCALAPPDATA%\Octelyo\octelyo.db` vs `%LOCALAPPDATA%\OctetLedger\octetledger.db`).
3. **Ne jamais invoquer** la CLI `octetledger.exe` depuis Octelyo.
4. **Ne jamais dupliquer** le code de `OctetLedger.Core` : référencer le sous-module ou étendre `Octelyo.Engine`.
5. **Aucune télémétrie**, aucune publicité, aucun service cloud, aucun pilote noyau personnalisé.
6. **Aucune chaîne visible codée en dur** dans `Octelyo.App` : tout texte passe par `Octelyo.Localization`.
7. **Avalonia 12** : les liaisons compilées sont actives par défaut (`x:DataType` obligatoire sur les vues et `DataTemplate`).
8. **Internationalisation** : conserver les 15 langues alignées sur Moneta (`en-US` en repli) et normaliser les textes en Unicode NFC.
9. **Qualité** : `TreatWarningsAsErrors=true`, `NuGetAuditMode=all`, builds déterministes.
10. **Honnêteté technique** : distinguer clairement compilation, tests simulés, exécution réelle, qualification native et fonctionnalités planifiées.
