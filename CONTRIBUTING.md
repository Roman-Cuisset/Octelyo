# Contribuer à Octelyo

Merci de votre intérêt pour **Octelyo** (`1.0.0-rc.3`, **en cours de développement actif — qualification finale Windows**).

Le code source est désormais **public** sur GitHub. Les signalements de bugs et suggestions sont ouverts via GitHub Issues (retirez toute donnée personnelle des journaux et captures avant envoi).

## Prérequis

- SDK .NET 10 LTS (conforme à `global.json`).
- Git avec prise en charge des sous-modules (`git clone --recurse-submodules`).

## Flux de travail

1. Créez une branche dédiée depuis `main`.
2. Respectez `.editorconfig`, les liaisons compilées Avalonia (`x:DataType`) et l'absence de chaînes visibles codées en dur (utilisez `Octelyo.Localization`).
3. Exécutez `dotnet build Octelyo.slnx -c Release` (avertissements traités comme erreurs) et `dotnet test Octelyo.slnx -c Release`.
4. Ne modifiez pas `deps/octet-ledger` directement depuis Octelyo : les évolutions du moteur commun se font dans le dépôt `Roman-Cuisset/octet-ledger` puis sont épinglées par mise à jour contrôlée du commit de sous-module.
5. Ne commitez aucun secret, fichier `.db` personnel ou artefact compilé.

## Licence des contributions

Toute contribution soumise à Octelyo est placée sous licence **GNU GPL v3.0** ([LICENSE](LICENSE)).
