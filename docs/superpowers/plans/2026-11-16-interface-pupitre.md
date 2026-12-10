# Interface « Pupitre » — plan de réalisation

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remplacer l'interface web d'AstroHub par l'interface « Pupitre » : tableau de bord en blocs déplaçables, bloc Séquence, historique des images, français/anglais, nuit rouge.

**Architecture:** Le serveur .NET reste propriétaire de l'état et gagne quatre briques (mesure d'étoiles, index des captures, stockage des dispositions, résumé de progression) plus des messages à codes traduisibles. Le client est réécrit en modules JavaScript natifs servis depuis `wwwroot`, un module par bloc, posé sur GridStack ; l'ancienne interface est déplacée sous `/classic/`.

**Tech Stack:** .NET 10 / ASP.NET Core minimal API, xUnit ; JavaScript ES modules sans compilation, GridStack (MIT) et polices IBM Plex (OFL) embarquées ; tests JS avec `node --test` (Node sert aux tests uniquement).

**Spec:** `docs/superpowers/specs/2026-11-16-interface-pupitre-design.md`

## Global Constraints

- Aucune étape de compilation côté client ; aucun chargement depuis Internet (pas de CDN) : tout est dans `wwwroot/vendor`.
- L'API existante reste compatible ; l'ancienne interface reste servie sous `/classic/`.
- Jetons : fond `#0b0b0a`, filets `#2c2a25`, texte `#e4dfd2`, secondaire `#a39d8d`, accent `#f2a33a`. Nuit rouge : `#ff5a4d` sur `#000`, filets `#5c1d18`. Aucun `border-radius`, ombre, dégradé décoratif ni emoji.
- Polices : IBM Plex Sans Condensed (libellés), IBM Plex Mono (données).
- Zones tactiles ≥ 44 px (≥ 60 px en nuit rouge) ; contraste de texte ≥ 4,5:1 ; tout utilisable au clavier.
- Tout texte visible passe par `t(clé)` ; `fr.json` et `en.json` ont exactement les mêmes clés.
- Un bloc sans son matériel s'affiche avec la raison ; il ne disparaît pas.
- Fichiers sources en UTF-8 sans BOM, en-tête de licence MPL-2.0 comme l'existant.
- Commandes : `dotnet test tests\AstroHub.Tests` ; `node --test tests\web`. Les étapes « Commit » ne s'appliquent que si Lucas a demandé un dépôt git.

## Review Focus

1. Ligne illisible ou tronquée dans `captures/index.jsonl` (coupure de courant) : l'historique charge le reste, ne plante pas. → Tâche 2.
2. Disposition enregistrée citant un bloc inconnu, ou des tailles hors grille : le bloc inconnu est ignoré, les tailles sont bornées, les blocs absents de la disposition s'ajoutent à la fin. → Tâche 7.
3. Image sans étoile, saturée ou uniforme : `StarCount` 0 et HFR `null`, sans exception ni valeur aberrante. → Tâche 1.
4. Clé de traduction ou code de message absent : l'interface affiche le texte de repli du serveur, sinon la clé ; jamais une case vide. → Tâches 5 et 6.
5. Fichier FITS supprimé ou déplacé après coup : la vignette reste, `preview.png` répond 404 et le bloc Image affiche « fichier introuvable ». → Tâches 2 et 8.

---

### Task 1 : Mesure d'étoiles (HFR, nombre)

**Files:**
- Create: `src/AstroHub.Server/Imaging/StarMeasure.cs`
- Test: `tests/AstroHub.Tests/StarMeasureTests.cs`

**Interfaces:**
- Produces: `public sealed record StarStats(int StarCount, double? MedianHfr);` et `public static StarStats StarMeasure.Measure(float[] pixels, int width, int height)`.

- [ ] **Step 1 : tests en échec**

```csharp
[Fact] public void Counts_synthetic_gaussian_stars_and_reports_their_hfr()
{   // 12 étoiles gaussiennes sigma 2 px sur fond 100 + bruit 3 : HFR théorique ≈ 1,177 × sigma
    var s = StarMeasure.Measure(Synthetic(640, 480, stars: 12, sigma: 2.0), 640, 480);
    Assert.InRange(s.StarCount, 11, 12);
    Assert.InRange(s.MedianHfr!.Value, 1.9, 2.9);
}
[Fact] public void Wider_stars_give_a_larger_hfr()   // sigma 4 > sigma 2
[Fact] public void Flat_image_has_no_stars()         // StarCount == 0, MedianHfr == null
[Fact] public void Saturated_image_does_not_throw()  // tous pixels à 65535 → 0 étoile, null
[Fact] public void Tiny_image_does_not_throw()       // 4×4
```

- [ ] **Step 2 :** `dotnet test tests\AstroHub.Tests --filter StarMeasureTests` → échec de compilation.
- [ ] **Step 3 : implémenter `Measure`.** Algorithme imposé par la spec : seuil = médiane + 5 × (1,4826 × MAD) ; taches connexes (4-voisins) de 3 à 2 000 pixels, rejetées si elles touchent le bord ; par tache, centroïde pondéré puis HFR = Σ(flux × distance) / Σ flux, flux = pixel − médiane ; résultat = médiane des HFR. Travailler sur une image réduite pour que le grand côté ≤ 1 024 px et multiplier le HFR par le facteur de réduction.
- [ ] **Step 4 :** même commande → 5 tests passent.
- [ ] **Step 5 :** Commit `feat: star count and HFR measure`.

### Task 2 : Index des captures et API d'historique

**Files:**
- Create: `src/AstroHub.Server/CaptureIndex.cs`
- Modify: `src/AstroHub.Sequencer.Items/ImageStore.cs` (`ImageMetadata`), `src/AstroHub.Sequencer.Items/Items.cs` (`TakeExposure` passe filtre et gain), `src/AstroHub.Server/Session.cs` (`SetLatestAsync`, `PreviewingImageStore`), `src/AstroHub.Server/Program.cs`
- Test: `tests/AstroHub.Tests/CaptureIndexTests.cs`

**Interfaces:**
- Consumes: `StarMeasure.Measure`, `FitsPreview.Read`, `FitsPreview.ToPng(byte[] fits, int maxWidth)`.
- Produces:
  - `ImageMetadata(string Target, DeviceRole Role, string ImageType, int Index, string? Filter = null, int? Gain = null)`
  - `public sealed record CaptureEntry(long Id, DateTimeOffset Time, string Target, string Role, string? Filter, string ImageType, double ExposureSeconds, int? Gain, string? Path, double Median, double? Hfr, int Stars, bool Preview);`
  - `public sealed class CaptureIndex(string capturesRoot, int maxEntries = 5000, int maxPreviews = 20)` avec `CaptureEntry Add(CaptureEntry entry, byte[] thumbPng, byte[]? previewPng = null)` (attribue `Id`), `IReadOnlyList<CaptureEntry> List(int limit, long? before)` (plus récentes d'abord), `CaptureEntry? Get(long id)`, `byte[]? Thumb(long id)`, `byte[]? PreviewPng(long id)` (régénère depuis `Path`, `null` si le fichier manque).
  - HTTP : `GET /api/images?limit=50&before=<id>` → `CaptureEntry[]` ; `GET /api/images/{id}/thumb.png` ; `GET /api/images/{id}/preview.png` (404 si introuvable).
  - Message WebSocket existant `image` : gagne le champ `entry` (la `CaptureEntry`).

- [ ] **Step 1 : tests en échec** : `Add_assigns_increasing_ids_and_lists_newest_first` ; `Persists_saved_frames_across_restart` (nouvelle instance sur le même dossier : mêmes entrées, l'identifiant suivant continue) ; `Previews_stay_in_memory_and_are_capped_at_20` (25 aperçus → 20, rien dans `index.jsonl`) ; `Index_is_capped_at_max_entries` (max 5, 8 ajouts → 5, vignettes des 3 plus anciennes supprimées) ; `Skips_a_corrupted_line` (ajouter `{"id":` tronqué au fichier → les autres chargent) ; `PreviewPng_returns_null_when_the_fits_is_gone` ; `List_before_pages_backwards`.
- [ ] **Step 2 :** `dotnet test tests\AstroHub.Tests --filter CaptureIndexTests` → échec.
- [ ] **Step 3 : implémenter `CaptureIndex`.** Poses enregistrées : une ligne JSON par entrée dans `<capturesRoot>/index.jsonl`, vignette `<capturesRoot>/.thumbs/<id>.png`. Aperçus : en mémoire seulement (entrée, vignette et PNG complet). Accès protégés par un verrou.
- [ ] **Step 4 : brancher.** Dans `Session`, un seul `CaptureIndex` sur `CapturesPath` ; `SetLatestAsync` calcule vignette (`ToPng(data, 320)`) et `StarMeasure`, appelle `Add` (aperçu : `Preview = true`, `Path = null`, cible = cible courante ou `""`), diffuse `entry`. `TakeExposure` renseigne `Filter` et `Gain` dans `ImageMetadata`. Ajouter les trois routes dans `Program.cs`.
- [ ] **Step 5 :** `dotnet test tests\AstroHub.Tests` → tout passe (38 existants + nouveaux).
- [ ] **Step 6 :** Commit `feat: capture history index and API`.

### Task 3 : Stockage des dispositions

**Files:**
- Create: `src/AstroHub.Server/Layouts.cs`
- Modify: `src/AstroHub.Server/Session.cs`, `src/AstroHub.Server/Program.cs`
- Test: `tests/AstroHub.Tests/LayoutTests.cs`

**Interfaces:**
- Produces: `public sealed record BlockPlacement(string Id, int X, int Y, int W, int H, bool Hidden = false);` ; `public sealed class LayoutBook { public List<BlockPlacement>? Wide { get; set; } public List<BlockPlacement>? Narrow { get; set; } public LayoutBook Normalized(); }` ; HTTP `GET /api/layout` → `LayoutBook` (`null` = disposition d'usine, définie côté client) ; `PUT /api/layout` (corps `LayoutBook`) → 200, diffuse `{type:"layout", layout}` à tous les clients ; JSON invalide → 400.

- [ ] **Step 1 : tests en échec** : `Normalized_clamps_sizes_to_the_12_column_grid` (W 40 → 12, X −3 → 0, H 0 → 1, X+W ≤ 12) ; `Normalized_drops_duplicate_ids_keeping_the_first` ; `Normalized_drops_blank_ids` ; `Round_trips_through_JsonStore`.
- [ ] **Step 2 :** filtre `LayoutTests` → échec.
- [ ] **Step 3 :** implémenter ; stockage `JsonStore<LayoutBook>` dans `<DataFolder>/layouts.json` ; `PUT` enregistre la version normalisée.
- [ ] **Step 4 :** tests passent.
- [ ] **Step 5 :** Commit `feat: dashboard layout storage`.

### Task 4 : Résumé de progression de la séquence

**Files:**
- Create: `src/AstroHub.Server/SequenceProgress.cs`
- Modify: `src/AstroHub.Sequencer.Items/Items.cs` (`TakeExposure.Completed`), `src/AstroHub.Server/Session.cs` (`Status()`)
- Test: `tests/AstroHub.Tests/SequenceProgressTests.cs`

**Interfaces:**
- Produces: `TakeExposure.Completed` (`int`, poses terminées dans l'exécution courante, remis à 0 par `ResetProgress`) ; `public sealed record SequenceProgressInfo(string? Target, string? CurrentName, string? CurrentTypeName, int? FrameIndex, int? FrameCount, int FramesDone, int FramesTotal, double RemainingSeconds, DateTimeOffset? EstimatedEnd, string? NextName);` ; `public static SequenceProgressInfo SequenceProgress.Compute(ISequenceContainer root, bool running, DateTimeOffset now)` ; champ `sequence.progress` dans l'état (mêmes noms en camelCase).

- [ ] **Step 1 : tests en échec** (séquence d'essai : Cible M42 → GoTo, boucle ×3 de [4 poses de 5 s, attente 2 s]) : `Fresh_sequence_counts_all_frames` (`FramesTotal == 12`, `FramesDone == 0`, `RemainingSeconds == root.GetEstimatedDuration().TotalSeconds`, `EstimatedEnd == null` car non lancée) ; `Mid_run_reports_target_current_frame_and_next_step` (exécution arrêtée pendant la 2ᵉ pose : `Target == "M42 — Orion"`, `CurrentTypeName == "Items.TakeExposure"`, `FrameIndex == 2`, `FrameCount == 4`, `NextName` = nom de l'attente, `EstimatedEnd == now + RemainingSeconds`) ; `Finished_sequence_has_nothing_remaining` (`RemainingSeconds == 0`, `FramesDone == FramesTotal`) ; `Empty_sequence_does_not_throw`.
- [ ] **Step 2 :** filtre `SequenceProgressTests` → échec.
- [ ] **Step 3 :** implémenter. Restant = durées estimées des éléments non terminés, moins la part déjà faite de l'élément `TakeExposure` en cours (`Completed × ExposureSeconds`), en tenant compte des itérations restantes des conteneurs en boucle.
- [ ] **Step 4 :** tests passent ; `Status()` expose `sequence.progress`.
- [ ] **Step 5 :** Commit `feat: sequence progress summary`.

### Task 5 : Messages à codes et dictionnaires

**Files:**
- Create: `src/AstroHub.Server/wwwroot/i18n/fr.json`, `src/AstroHub.Server/wwwroot/i18n/en.json`, `src/AstroHub.Server/MessageCodes.cs`, `src/AstroHub.Server/ServerTexts.cs`
- Modify: `src/AstroHub.Sequencer.Core/Execution/Context.cs` (`SequenceEvent`), `src/AstroHub.Server/Session.cs`, `src/AstroHub.Server/Profile.cs`, `src/AstroHub.Server/Program.cs`, items de `src/AstroHub.Sequencer.Items/*.cs` qui publient des messages
- Test: `tests/AstroHub.Tests/MessageCodeTests.cs`

**Interfaces:**
- Produces:
  - `SequenceEvent` gagne en fin de liste `string? Code = null, IReadOnlyDictionary<string, object?>? Args = null` ; les messages `event`/`journal` du WebSocket portent `code` et `args`.
  - `public static class MessageCodes` : une constante `string` par message (`msg.equipment.connected`, `msg.autogoto.iteration`, …) ; `public sealed class UserException(string code, IReadOnlyDictionary<string, object?>? args, string message) : InvalidOperationException(message)` ; les réponses d'erreur de l'API portent `code` et `args` dans le `ProblemDetails`.
  - `public sealed class ServerTexts(string i18nFolder)` : `string Format(string language, string code, IReadOnlyDictionary<string, object?>? args)` — gabarits `{nom}` ; code inconnu → renvoie le code.
  - `Profile.Language` (`"fr"` par défaut, ou `"en"`).
  - Convention de clés des dictionnaires : `msg.*` (messages serveur), `ui.*` (interface), `block.<id>.*`, `role.<Role>`, `entity.<TypeName>.name`, `entity.<TypeName>.param.<nom>`, `status.<SequenceEntityStatus>`.
  - L'arbre de séquence (`Node`) gagne `params` : les valeurs des paramètres de l'entité, pour que le client compose le résumé dans sa langue.

- [ ] **Step 1 : tests en échec** : `Fr_and_en_have_exactly_the_same_keys` ; `Every_message_code_exists_in_both_dictionaries` (réflexion sur `MessageCodes`) ; `Every_registered_entity_has_a_name_in_both_dictionaries` (catalogue du registre → `entity.<TypeName>.name`) ; `Format_fills_placeholders` (`Format("en", MessageCodes.AutoGotoIteration, {i:2, arcmin:0.4})` contient `"2"` et `"0.4"`) ; `Format_unknown_code_returns_the_code` ; `Format_missing_argument_keeps_the_placeholder`.
- [ ] **Step 2 :** filtre `MessageCodeTests` → échec.
- [ ] **Step 3 :** implémenter `ServerTexts`, `MessageCodes`, `UserException` ; créer les deux dictionnaires avec toutes les clés `msg.*`, `role.*`, `entity.*`, `status.*`.
- [ ] **Step 4 : migrer** chaque `Journal(Info(...))`, chaque `throw new InvalidOperationException("…")` destiné à l'utilisateur dans `Session`, et chaque `SequenceEvent` publié par les items : code + arguments, texte de repli = `ServerTexts.Format(Profile.Language, …)`. Aucun texte français en dur ne reste dans ces chemins.
- [ ] **Step 5 :** `dotnet test tests\AstroHub.Tests` → tout passe.
- [ ] **Step 6 :** Commit `feat: translatable server messages (fr/en)`.

### Task 6 : Socle du client et coque Pupitre

**Files:**
- Move: `wwwroot/index.html`, `app.css`, `app.js`, `js/*` → `wwwroot/classic/` (chemins `data/…` corrigés en `/data/…`)
- Create: `wwwroot/index.html`, `wwwroot/css/tokens.css`, `css/shell.css`, `wwwroot/vendor/fonts/` (woff2 IBM Plex Sans Condensed 400/500/600, IBM Plex Mono 400/500/600, `fonts.css`, `OFL.txt`), `wwwroot/vendor/gridstack/` (`gridstack-all.js`, `gridstack.min.css`, `LICENSE`), `wwwroot/js/main.js`, `js/dom.js`, `js/i18n.js`, `js/store.js`, `js/shell.js`
- Test: `tests/web/i18n.test.mjs`

(tous les chemins `wwwroot/` sont sous `src/AstroHub.Server/`)

**Interfaces:**
- Produces:
  - `dom.js` : `el(tag, props, ...children)` (repris de l'existant).
  - `i18n.js` : `async loadLanguage(lang)`, `t(key, args?)`, `getLanguage()`, `setLanguage(lang)` (mémorise dans `localStorage`, redéclenche le rendu), `tMessage({code, args, message})`, `fmtNumber`, `fmtTime`, `fmtDuration`.
  - `store.js` : `store.status`, `store.subscribe(fn)`, `store.on(type, fn)` (`image`, `event`, `journal`, `layout`), `api(path, body?, method?)`, `apiJson(…)` ; reconnexion WebSocket avec attente croissante (comme l'existant).
  - `shell.js` : barre du haut (onglets `#shoot #plan #sky #gear #log`, bascule FR|EN, bascule nuit rouge, TSL, heure), rail gauche, barre d'état, `registerScreen(id, {mount(root), show?(), hide?()})`.
  - Langue initiale : `localStorage`, sinon `navigator.language` si elle commence par `fr` ou `en`, sinon `en`.

- [ ] **Step 1 : test en échec** `tests/web/i18n.test.mjs` : `t` remplit `{n}` ; clé absente → renvoie la clé ; `tMessage` avec code inconnu → renvoie `message` ; `tMessage` sans code ni message → chaîne vide ; `pickInitialLanguage('de-DE', null) === 'en'`, `('fr-CA', null) === 'fr'`, `('en-US', 'fr') === 'fr'`.
- [ ] **Step 2 :** `node --test tests\web` → échec.
- [ ] **Step 3 :** déplacer l'ancienne interface sous `classic/` ; vérifier que `http://localhost:8624/classic/` fonctionne en simulation.
- [ ] **Step 4 :** écrire `tokens.css` (jetons des Global Constraints, jeu `[data-night="red"]`), polices et GridStack embarqués, `dom.js`, `i18n.js`, `store.js`, `shell.js`, `index.html`, `main.js` ; ajouter les clés `ui.*` aux deux dictionnaires.
- [ ] **Step 5 :** `node --test tests\web` passe ; `dotnet test` passe (clés identiques) ; en simulation, la coque s'affiche, la bascule FR|EN change tous les libellés, l'onglet réseau du navigateur ne montre aucune requête hors du boîtier.
- [ ] **Step 6 :** Commit `feat: Pupitre shell, tokens, i18n and store`.

### Task 7 : Tableau de bord en blocs

**Files:**
- Create: `wwwroot/js/layout-model.js`, `wwwroot/js/dashboard.js`, `wwwroot/js/blocks/registry.js`, `wwwroot/css/blocks.css`
- Test: `tests/web/layout-model.test.mjs`

**Interfaces:**
- Consumes: `GET/PUT /api/layout`, message `layout`, `store`, `t`.
- Produces:
  - Contrat d'un bloc : `export default { id, titleKey, min: {w, h}, requires?: 'Mount'|'Guider'|'Focuser'|'FilterWheel'|'Main', mount(body, ctx) → { update(status), destroy?() } }` ; `ctx = { t, api, apiJson, store, el }`.
  - `registry.js` : `register(block)`, `all()`, `get(id)`.
  - `layout-model.js` (pur) : `FACTORY = { wide: BlockPlacement[], narrow: BlockPlacement[] }` ; `resolve(saved, blockIds, mode)` → placements complets ; `moveUp(list, id)`, `moveDown(list, id)`, `setHidden(list, id, hidden)`.
  - `dashboard.js` : écran `shoot`. Largeur ≥ 700 px : GridStack 12 colonnes, `cellHeight` 56 px, marge 0 (filets partagés). Sinon : colonne unique dans l'ordre `narrow`. Bouton « Disposition » → poignées, masquer, « Ajouter un bloc », Enregistrer / Annuler / Réinitialiser.
  - Un bloc dont `requires` n'est pas connecté affiche `t('block.unavailable.<Role>')` à la place de son contenu.

- [ ] **Step 1 : tests en échec** : `resolve(null, ids, 'wide')` = `FACTORY.wide` filtré sur `ids` ; un identifiant enregistré inconnu est écarté ; un bloc absent de la disposition enregistrée est ajouté à la fin, visible ; `W` 40 est ramené à 12 ; `moveUp` du premier ne change rien ; `setHidden` ne touche que l'identifiant visé ; aucune fonction ne modifie son argument.
- [ ] **Step 2 :** `node --test tests\web` → échec.
- [ ] **Step 3 :** implémenter `layout-model.js`, `registry.js`, `dashboard.js`, `blocks.css` (en-tête de bloc : libellé 11 px capitales espacées, filet bas ; pas de carte).
- [ ] **Step 4 :** tests passent ; en simulation avec deux blocs factices : déplacer, redimensionner, masquer, enregistrer, recharger → la disposition tient ; un second onglet reçoit la disposition sans recharger ; à 390 px de large, colonne unique et flèches.
- [ ] **Step 5 :** Commit `feat: customizable block dashboard`.

### Task 8 : Blocs de prise de vue

**Files:**
- Create: `wwwroot/js/blocks/image.js`, `exposure.js`, `pointing.js`, `sequence.js`, `history.js`, `wwwroot/js/sequence-summary.js`
- Test: `tests/web/sequence-summary.test.mjs`

**Interfaces:**
- Consumes: contrat de bloc (Tâche 7), `sequence.progress` (Tâche 4), `/api/images*` et `entry` (Tâche 2), `/api/camera/preview`, `/api/solve`, `/api/mount/center`, `/api/sequence/start|stop`, `Catalog.openPicker` (porté en Tâche 10 ; d'ici là, import depuis `classic`).
- Produces: `sequence-summary.js` (pur) : `summarize(node, t)` → résumé d'un nœud de séquence à partir de `node.typeName` et `node.params` ; `progressLine(progress, t)`. Événement `store.on('review', entry|null)` : image passée en revue (`null` = retour au direct).

- [ ] **Step 1 : tests en échec** : `summarize` d'un `Items.TakeExposure` `{count:4, exposureSeconds:5, filter:'L'}` donne `4 × 5 s · L` en `fr` et en `en` (séparateur décimal selon la langue pour 2,5 s / 2.5 s) ; type inconnu → liste `clé : valeur` ; `progressLine` avec `frameIndex 12, frameCount 40, remainingSeconds 3360` contient `12 / 40` et `56 min` ; `progress` nul → `t('block.sequence.idle')`.
- [ ] **Step 2 :** `node --test tests\web` → échec.
- [ ] **Step 3 :** implémenter les cinq blocs.
  - **image** : dernière image ou image en revue ; incrustations cible/coordonnées résolues, caméra et pose, HFR et étoiles ; « Revenir au direct » ; `preview.png` en 404 → `t('block.image.missing')`.
  - **exposure** : caméra (rôle), durée, déclencher ; désactivé pendant une séquence.
  - **pointing** : cible (catalogue), Résoudre, Centrer, dernier résultat.
  - **sequence** : `progressLine`, barre, étape suivante, heure de fin ; Démarrer / Arrêter ; arbre dépliable avec `summarize`.
  - **history** : bandeau de vignettes (les 50 dernières, pagination `before` au défilement), marque « aperçu », appui → `review`.
- [ ] **Step 4 :** tests passent ; en simulation : aperçu, résolution, centrage, séquence d'essai suivie jusqu'au bout dans le bloc Séquence, revue d'une pose puis retour au direct.
- [ ] **Step 5 :** Commit `feat: capture blocks (image, exposure, pointing, sequence, history)`.

### Task 9 : Blocs d'appareils et panneaux du rail

**Files:**
- Create: `wwwroot/js/blocks/guiding.js`, `mount.js`, `focuser.js`, `filters.js`, `camera.js`, `night.js`, `log.js`, `wwwroot/js/drawer.js`

**Interfaces:**
- Consumes: contrat de bloc, `equipment.roles[].details`, `/api/device/{command}` (`park`, `filter`, `focus`, `cool`, `guide_start`, `guide_stop`, `guide_dither`), `night`, journal.
- Produces: `drawer.js` : `openDrawer(blockId)` — ouvre un bloc dans un panneau par-dessus le tableau de bord (rail gauche) ; fermeture par Échap et bouton.

- [ ] **Step 1 :** implémenter les sept blocs (mêmes commandes et mêmes données que les cartes de l'écran Équipement actuel) ; **guiding** trace les 60 derniers écarts RMS reçus ; chacun déclare `requires` quand il dépend d'un appareil.
- [ ] **Step 2 :** brancher le rail gauche sur `openDrawer` ; icône grisée et libellé `block.unavailable.<Role>` quand l'appareil manque.
- [ ] **Step 3 :** en simulation : chaque commande agit (parquer, filtre, focus ±, guider, dither) ; en mode INDI sans focuseur, le bloc Mise au point affiche la raison ; navigation complète au clavier.
- [ ] **Step 4 :** `dotnet test` et `node --test tests\web` passent (clés des dictionnaires).
- [ ] **Step 5 :** Commit `feat: device blocks and rail drawers`.

### Task 10 : Écrans Plan, Ciel, Équipement, Journal

**Files:**
- Create: `wwwroot/js/lib/astro.js`, `wwwroot/js/lib/catalog.js`, `wwwroot/js/screens/plan.js`, `sky.js`, `gear.js`, `log.js`, `wwwroot/css/screens.css`

**Interfaces:**
- Consumes: modules de `classic/js` (source du portage), `registerScreen`, `t`.
- Produces: `catalog.js` exporte `openPicker(onPick, preset?)`, `load()`, `search(…)` ; `astro.js` exporte les fonctions actuelles de l'objet `Astro`.

- [ ] **Step 1 :** porter chaque module en module ES : mêmes fonctions, appels `t()` à la place des textes en dur, styles Pupitre, aucun changement de comportement. Le planétarium lit ses couleurs dans les jetons (y compris nuit rouge).
- [ ] **Step 2 :** basculer `pointing.js` sur `lib/catalog.js`.
- [ ] **Step 3 :** en simulation, en `fr` puis en `en` : créer un plan depuis le catalogue, l'activer, le lancer ; GoTo depuis le planétarium ; changer un rôle dans Équipement et reconnecter ; le journal est traduit.
- [ ] **Step 4 :** recherche de texte français restant : `Select-String wwwroot\js -Pattern "[éèàçù]" -Exclude *.json` ne renvoie que des commentaires.
- [ ] **Step 5 :** Commit `feat: port plan, sky, gear and log screens to Pupitre`.

### Task 11 : Nuit rouge, accessibilité et recette

**Files:**
- Modify: `wwwroot/css/tokens.css`, `shell.css`, `blocks.css`, `screens.css`, `README.md`, `scripts/publish-rpi.ps1` (si la liste des fichiers publiés est explicite)

- [ ] **Step 1 :** nuit rouge : `[data-night="red"]` remplace les jetons, teinte l'image (`filter` sur le bloc Image et le planétarium), porte les zones tactiles à 60 px ; préférence mémorisée par navigateur.
- [ ] **Step 2 :** passe d'accessibilité : focus visible, ordre de tabulation, `aria-label` des boutons à icône, contrastes ≥ 4,5:1 dans les deux jeux de jetons.
- [ ] **Step 3 : recette de la spec**, en simulation, sur PC puis à 390 px : disposition persistante ; séquence suivie jusqu'à la fin ; revue d'une pose ; bascule FR/EN pendant une séquence sans texte résiduel ; nuit rouge ; coupure réseau du client pendant une séquence, qui continue ; aucune requête hors boîtier.
- [ ] **Step 4 :** mettre à jour `README.md` (nouvelle interface, `/classic/`, langues) ; `.\scripts\publish-rpi.ps1` produit un paquet contenant `wwwroot/vendor`, `i18n` et `classic`.
- [ ] **Step 5 :** `dotnet test tests\AstroHub.Tests` et `node --test tests\web` passent.
- [ ] **Step 6 :** Commit `feat: red night mode, accessibility pass, docs`.
