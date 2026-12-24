# Design System — Octelyo (`0.2.0-alpha`)

Ce document définit l'architecture graphique centralisée d'Octelyo, construite avec Avalonia 12 et MVVM.

## 1. Direction artistique

Octelyo associe :
- la sobriété et la hiérarchie structurelle de **Linear**,
- la fluidité et la légèreté visuelle de **Raycast**,
- l'accessibilité et l'intégration système native de **Fluent Design**.

Principes retenus :
- Surfaces épurées, bordures fines (`1 px`), coins légèrement arrondis (`6–16 px`).
- Zéro ombre lourde, zéro transparence décorative excessive, zéro animation permanente.
- Lisibilité immédiate pour un public non technique, avec états vides honnêtes et séparation stricte du mode démonstration.

## 2. Identité de marque et logo

- **Nom officiel** : Octelyo — mot-symbole **`octelyo`** en minuscules géométriques arrondies.
- **Couleurs fixes du logo** : Turquoise `#14B8A6`, Indigo `#818CF8` (indépendantes de la palette d'interface choisie).
- **Variantes** :
  - `Minimal` (couleurs plates) : utilisée automatiquement jusqu'à **48 px** (`OctelyoLogo.PremiumThresholdDip = 48.0`), barre des tâches, barre de titre et zone de notification.
  - `Premium` (dégradés subtils) : utilisée au-dessus de **48 px** (écran À propos, accueil initial, présentations et exports haute définition).
- **Réglage du seuil** : le contrôle visuel des tailles `16, 20, 24, 32, 40, 48, 64 px` confirme que `48 px` est un seuil optimal sur fond clair (`#F5F7FA`) comme sur fond sombre (`#0F172A`).
- Les ressources externes (`SVG`, `PNG`, `ICO`, `tray`, `linux`, `macos`) sont décrites dans [`assets/README.md`](../assets/README.md).

## 3. Tokens de thème et contrastes (WCAG 2.2 AA)

Définis centralement dans [`src/Octelyo.App/Styles/DesignTokens.axaml`](../src/Octelyo.App/Styles/DesignTokens.axaml) et [`src/Octelyo.App/Services/ThemeService.cs`](../src/Octelyo.App/Services/ThemeService.cs) :

| Rôle | Sombre (`Dark`) | Clair (`Light`) |
|---|---|---|
| Fond principal | `#0F172A` | `#F5F7FA` |
| Barre de titre / barre latérale | `#0B1221` | `#FFFFFF` |
| Surface carte | `#151F33` | `#FFFFFF` |
| Surface élevée (modales) | `#1C2942` | `#F8FAFC` |
| Bordure | `#26344E` | `#D8E0EB` |
| Texte principal | `#F8FAFC` | `#0F172A` |
| Texte secondaire | `#9EB0C7` | `#475569` |
| Texte discret | `#7D91AB` | `#64748B` |

Toutes les couleurs de texte principales, secondaires et d'accentuation textuelle (`OctelyoAccentPrimaryTextBrush`, `OctelyoAccentSecondaryTextBrush`) sont **ajustées automatiquement selon le thème effectif** (y compris en mode `Système`) pour dépasser le ratio de contraste **4,5:1** (WCAG 2.2 AA).

## 4. Quatre palettes indépendantes du thème

| Palette | Réception (Download) | Envoi (Upload) | Texte clair | Texte sombre |
|---|---|---|---|---|
| **Turquoise & Indigo (défaut)** | `#14B8A6` | `#818CF8` | `#0F766E` / `#4338CA` | `#5EEAD4` / `#A5B4FC` |
| **Indigo** | `#818CF8` | `#38BDF8` | `#4338CA` / `#0369A1` | `#A5B4FC` / `#7DD3FC` |
| **Bleu** | `#3B82F6` | `#A78BFA` | `#1D4ED8` / `#6D28D9` | `#93C5FD` / `#C4B5FD` |
| **Émeraude** | `#10B981` | `#F59E0B` | `#047857` / `#B45309` | `#6EE7B7` / `#FCD34D` |

La couleur n'est **jamais** le seul vecteur d'information :
- Icônes distinctes `↓` (réception) et `↑` (envoi) dans les cartes, légendes et infobulles.
- Style de tracé différencié (ligne continue pour réception, pointillée pour envoi) sur les graphiques combinés.
- Libellés textuels systématiques et indicateurs de focus clavier visibles.

## 5. Typographie et polices de repli

- Police principale : `Segoe UI Variable Text, Segoe UI, Inter, Noto Sans, PingFang SC, Hiragino Sans, Microsoft YaHei, Yu Gothic, sans-serif`.
- Police titres/KPI : `Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI, Inter, Noto Sans, sans-serif`.
- Aucune police propriétaire n'est redistribuée dans le dépôt.
- `Avalonia.Fonts.Inter` (MIT) assure un repli cohérent sous Linux et macOS.

## 6. Icônes vectorielles

Toutes les icônes d'interface sont des tracés géométriques originaux (`StreamGeometry`, grille `24×24`, épaisseur `1,75 px`, extrémités arrondies) définis dans [`src/Octelyo.App/Styles/Icons.axaml`](../src/Octelyo.App/Styles/Icons.axaml), sous licence **GPL-3.0**. Aucune icône propriétaire (Linear, Raycast, Segoe MDL2) n'a été copiée.

## 7. Évaluation des bibliothèques de graphiques (Avalonia 12)

| Option | Licence | Compatibilité Avalonia 12 | Empreinte / Risques | Décision |
|---|---|---|---|---|
| **Avalonia Charts** | Commerciale (Accelerate) | Native | Dépendance commerciale interdite | Rejetée |
| **LiveChartsCore.SkiaSharpView.Avalonia** | MIT | `v2.2.0+` | Dépendance plus lourde, wrappers Skia/HarfBuzz additionnels | Alternative future documentée |
| **ScottPlot.Avalonia** | MIT | `v5.1.59+` | Style orienté scientifique, poids binaire plus élevé | Alternative future documentée |
| **OxyPlot.Avalonia** | MIT | Maintenance limitée | Rendu visuel daté | Rejetée |
| **Contrôles natifs Avalonia (`DrawingContext`)** | GPL-3.0 (interne) | Native `12.2.2` | **Zéro dépendance supplémentaire**, léger, thèmes/palettes instantanés, tooltips, zoom molette, aires/courbes/barres | **Retenue (M2)** |

## 8. Composants réutilisables

- `OctelyoLogo` : rendu vectoriel du symbole officiel (`Auto`, `Premium`, `Minimal`).
- `TrafficChartControl` : graphiques interactifs (`Area`, `Line`, `Bar`), filtres `Total`/`Download`/`Upload`, survol + infobulle régionale, zoom molette (double-clic pour réinitialiser).
- `SparklineControl` : courbe de tendance compacte.
- `DonutSplitControl` : anneau de répartition réception/envoi.
- Classes de styles centralisées (`OctelyoStyles.axaml`) : `card`, `cardCompact`, `cardSubtle`, `bannerDemo`, `bannerInfo`, `bannerWarning`, `badge*`, `primaryBtn`, `secondaryBtn`, `chipBtn`, `navItem`, `catTab`, `winCtrl`, `kpiValue`, `sectionLabel`.

## 9. Accessibilité et responsive

- Raccourcis clavier : `Ctrl+1` à `Ctrl+5` (navigation), `F11` / `Échap` (plein écran), tabulation complète avec anneau de focus visible (`OctelyoFocusBorderBrush`).
- `AutomationProperties.Name` et `ToolTip.Tip` sur tous les boutons iconiques, onglets et champs.
- Barre latérale rétractable (`236 px` ↔ `68 px`), passage compact automatique en dessous de `900 px` de largeur logique.
- Option **Réduire les animations** persistée dans `settings.json`.
- Restauration sécurisée de la position de fenêtre (`WindowPlacementService`) en cas d'écran déconnecté ou de changement de DPI.
