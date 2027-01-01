# Castle Story Fix – Mod Manager: modding guide

The Mod Manager (`castlestoryfix.modmanager`) lists every BepInEx plugin in the in-game **MODS** menu, shows its
settings, checks dependencies, imports mods from a `.zip`, and reapplies settings without restarting the game.
Any BepInEx 5 plugin shows up automatically. Everything below is optional, but makes your mod look and behave better.

## Folder layout

```
BepInEx\plugins\CastleStoryFix\<YourMod>\     (or any folder under BepInEx\plugins)
  YourMod.dll
  manifest.json        description, dependencies (below)
  preview.png          optional picture shown at the top of the mod sheet (right column), scaled to fit
  changelog.txt        optional, shown by the "What's new" button
  README.md            optional, shown by the "README" button (Markdown, made readable)
  lang\fr.json, en.json  optional translated labels (below)
  lua\...              optional Lua overrides (below)
```

## manifest.json

```json
{
  "id": "yourname.yourmod",
  "order": 10,
  "name": "Your Mod",
  "version": "1.2.0",
  "author": "Your Name",
  "github": "yourname/yourrepo",
  "description": "One short line (max ~50 characters).",
  "details": "Optional longer text, opened by the README button of the mod sheet.",
  "game": "Castle Story 1.1 (BepInEx 5.4)",
  "assembly": "YourMod.dll",
  "requires": [
    { "id": "castlestoryfix.modmanager", "version": "1.22.0", "name": "Mod Manager", "reason": "uses its API" }
  ],
  "optional": [
    { "id": "castlestoryfix.incendie", "version": "2.10.0", "name": "Fire", "reason": "burning barrels" }
  ],
  "conflicts": [
    { "id": "someone.othermod", "name": "Other Mod", "reason": "patches the same AI" }
  ],
  "multiplayer": "shared"
}
```

| Key | Meaning |
|---|---|
| `id` | Your BepInEx plugin GUID. Required. |
| `name`, `version`, `author` | Shown in the menu. `version` is compared with `requires[].version`. |
| `description` | Short line shown in the mod sheet (cut after ~300 characters). `details` (optional): longer text, opened by the **README** button of the sheet when the folder has no `README.md`. |
| `assembly` | Main DLL of the mod. |
| `order` | Optional. Position in the MODS list, ascending; mods without it come after, by name. |
| `website` | Optional. Project page. |
| `github` | Optional. Your GitHub repository (`"owner/repo"`, or its `https://github.com/...` address). Enables update checks, see below. |
| `requires` | Mods yours cannot run without. `version` = minimum version. |
| `optional` | Mods that add something to yours. Missing ones are only listed. |
| `conflicts` | Mods that must not be installed together with yours (only shown when installed). |
| `multiplayer` | `"shared"` (default): every player must have the same version. `"local"`: client-side only, not compared. |

A dependency entry has `id` (required), `version` (minimum, optional), `name` and `reason` (shown to the player).

## Settings

Use normal BepInEx config entries (`Config.Bind`). Each config section becomes a collapsible group on your mod page.
Keep descriptions short (one sentence); the default value is appended automatically.

## Translated labels: `lang\<code>.json`

Write your config keys, sections, descriptions and manifest in one language (the one of your code), then add one file
per extra language in a `lang` folder next to your DLL: `lang\fr.json` (game in French) or `lang\en.json` (any other
language). Only display changes: the keys in the player's `.cfg` file stay the same.

```json
{
  "name": "Mod name shown in the list (if it differs in this language).",
  "description": "Short description shown on the mod sheet.",
  "details": "Optional long text (README button).",
  "dependencies": { "castlestoryfix.modmanager": { "name": "Mod Manager", "reason": "Reason shown for this entry." } },
  "sections": { "Workers": "Ouvriers" },
  "settings": {
    "Workers/Alarm": { "name": "Alarme", "description": "One short sentence." },
    "Tasks/Max zone radius": { "name": "Rayon maximal des zones", "format": "{0} blocs" },
    "Tools/Starter kit": { "name": "Kit de départ", "values": { "None": "Aucun", "Wooden tools": "Outils en bois" } }
  }
}
```

`sections` keys are section names (or a full nested path `A/B`, segments joined by `/` without spaces, as the menu
trims them); `settings` keys are `Section/Key` as in `Config.Bind` (the section exactly as written in your code);
`format` replaces the unit of a numeric value (like the `format:` tag); `values` (1.32.0) gives the text shown for each
choice of a choice setting (`AcceptableValueList` or an enum): keys are the values as the `.cfg` file writes them (case
ignored), shown on the setting's button and in "(default: …)"; the file still stores your code's value, and a choice
missing from the table shows it as is (older Managers ignore `values`); `dependencies` keys are the `id` of a
`requires`, `optional` or `conflicts` entry of your manifest (its `name` is only shown when that mod is not installed).
Anything missing falls back to your code. Files are read again on *Refresh*.
For text your mod shows itself, use `ModLang.T("texte français", "English text")`, or `ModLang.French` / `ModLang.Code`.
Lua has no direct access: publish a small function from your C# that returns `ModLang.French` (Better IA does it with
`Project.IsGameFrench()`), and pick the text in Lua.

## Recipes: `ModRecipes` (1.29.0)

A building cost the player can edit is a text setting: `"10 planks, 2 cogs, 1 iron ingot"`. `ModRecipes` binds it with the
`recipe:` tag (the Mods menu then shows an *Edit* button with one slider per ingredient), reads it, and shows it in the
game language. The file keeps the English names; the reader also accepts the French ones (`"10 planches, 2 engrenages"`),
any case, singular or plural, and `Bind` rewrites a French value in English once (same amounts).

```csharp
ConfigEntry<string> recipe = ModRecipes.Bind(Config, "My tower", "Recipe", "10 planks, 2 cogs", "Building cost.", 40, ModRecipes.DefaultMax);
KeyValuePair<Type, int>[] cost = ModRecipes.ParseTypes(recipe.Value, ModRecipes.DefaultMax, rejected); // game types + amounts
string shown = ModRecipes.Display(recipe.Value, (string)recipe.DefaultValue, ModRecipes.DefaultMax); // "10 planches, 2 engrenages" in French
```

Ingredients (English plural as written in the file): logs, planks, sticks, stones (rubble), stone bricks, clay,
terracotta, glass, iron ingots, cogs, springs, ropes, fabrics, sulfur. After renaming a setting (value copied from an
old key), call `ModRecipes.ToEnglish(entry, max)`. A `recipe:` tag listing other names still works as before (names
shown and written as given).

## Building in stages: `BuildStages` (1.30.0)

A blueprint made from an Atelier model can show its parts as the resources come in, like the game's catapult. Each
stage is a group of the model (its name, any case) tied to a recipe resource. `Whole`: the group appears when all of
that resource is delivered. `Progressive`: its parts appear one by one (default order: from the bottom, then back to
front, then left to right; or pass your own `order`, part id → rank). The blueprint's owner sees the stages, like
the game, and so do his allies when the Steam multiplayer mod sends them the blueprint (1.32.1).

```csharp
using CastleStoryFix.Modeling;

// renderers: the list you give to the blueprint's StateRenderer._renderers (renderers added after it are never staged)
BuildStages.Register(BlueprintKey.Name, model.Parts, renderers, new[] {
    new BuildStage("Chassis", typeof(PlankBlock), StageMode.Progressive),
    new BuildStage("Wheels", typeof(Cog)) }, recipe, Logger, "My tower");
BuildStages.UpdateRecipe(BlueprintKey.Name, newRecipe);   // after a recipe setting changed (Refresh)
```

Call `Register` again when the blueprint is rebuilt (hot reload). The game hooks are installed at the first call only.

## Refresh without restarting: `Refresh()`

Declare on your plugin class:

```csharp
public void Refresh()
{
    // copy your config values into your fields, re-register what depends on them
}
```

The Mod Manager calls it when the player presses **Refresh** in the main menu (never during a match), after the
config files have been re-read. Call it yourself at the end of `Awake`. It must be idempotent and cost nothing during
the game (no per-frame work, no `SettingChanged` handlers doing work in a match).

## Enabling / disabling

A disabled mod is a DLL renamed to `*.dll.disabled`. The player toggles mods by double-clicking them in the list or
with "Mod enabled" on the mod page; it takes effect at the next game start (a loaded DLL cannot be unloaded).

## Installing from a .zip

**Add (.zip)** copies the archive into `BepInEx\mods-to-install`, then installs it as a folder containing a
`manifest.json` (or the DLLs). Processed archives go to `mods-to-install\installed`, replaced versions to `backups`,
failed imports to `errors`, mods removed from the menu to `removed`. (Folders from 1.23 and earlier, `mods-a-installer`
and its French subfolders, are renamed at game start.) Remember that a mod is code running with the player's rights: publish your sources.

## Updates from GitHub

With `"github"` in your manifest, the Mod Manager looks for your latest **published GitHub Release** (drafts and
pre-releases are ignored) once per game launch, in the background, at most every 6 hours by default (player settings:
*Mises à jour*). It asks only `api.github.com/repos/<owner>/<repo>/releases/latest`, with a User-Agent naming the Mod
Manager; nothing else is sent. Answers are cached in `BepInEx\config\castlestoryfix.modmanager.updates.json`.

- The release **tag** is the version: `v1.3.0` or `1.3.0`, compared with your manifest `version`. A tag that is not a
  version number (e.g. `latest-build`) never announces an update.
- When your release is newer, the MODS list shows *Update x.y.z* under your mod's name, and its sheet an **Update** button.
- The button downloads a `.zip` **asset** of the release (https, from GitHub only, 100 MB max). With several `.zip`
  assets, the one whose name contains your mod's folder, DLL or name is chosen, otherwise the first one. GitHub's
  automatic source archives are never used. Without any `.zip` asset, the button opens the release page.
- The downloaded `.zip` is installed exactly like **Add (.zip)** (below). It may be the mod folder itself or a full
  package (`Install.bat`, `installer\`, `mods\<YourMod>\manifest.json`...): the folder whose `manifest.json` has your `id`
  is installed, the rest is ignored.

### Several mods in one repository (1.28.0)

A modpack can publish all its mods from **one repository**: every mod declares the same `"github"`, and the release
gets a `versions.json` asset giving each mod its own version (and, optionally, its own `.zip` asset):

```json
{
  "format": "csf-versions",
  "mods": {
    "yourname.mod1": { "version": "1.4.0", "asset": "YourPack-Mod1.zip" },
    "yourname.mod2": { "version": "0.3.0" }
  }
}
```

If several installed mods declare the same repository and its latest release has **no** `versions.json`, no update is
announced for any of them (the release tag is the pack's number, not a mod's).

- Each mod is compared with **its** version in `versions.json` (the release tag no longer counts). A mod missing from
  the file is never announced.
- **Update** downloads the mod's `asset` when it is named and attached to the release; otherwise a `.zip` of the
  release chosen as above (a full package works: only the folder with the mod's `id` is installed); otherwise the
  release page opens.
- One extra request per repository and per check (the `versions.json` download), cached with the release answer. If
  `versions.json` is attached but cannot be read, nothing is announced and it is retried at the next launch.
- Without `versions.json`, the tag rule above applies to every mod of the repository (unchanged).
- Castle Story Fix builds this file with `tools/make-versions.py` (`--zips` also makes one zip per mod).

## Thunderstore packages

Packages made for Thunderstore / r2modman work without changes. A `manifest.json` with `version_number` is read as a
Thunderstore manifest:

- `name` (underscores shown as spaces), `version_number`, `description`, `website_url`;
- `dependencies` (`"Author-Name-1.2.3"`) become required mods with a minimum version; `BepInEx-BepInExPack` is ignored;
- the package id is its folder name (`plugins\Author-Name\`, as r2modman installs it); once plugins are loaded, the
  package is linked to the BepInEx plugin whose DLL is in that folder, so its settings, switch and dependencies are one mod;
- a `website_url` pointing to a `github.com` repository enables update checks, like `"github"`;
- `icon.png` is used as the picture when there is no `preview.png`; the short `description` goes in the mod sheet, and `README.md` opens with its **README** button.

## Lua overrides

Files under `lua\` mirror the game's `Info\Lua` folder, without touching the game:

- `lua\<path>` replaces the game file;
- `lua\<path>.append` is inserted into the game file just before its final `return`.

## What goes in the Mod Manager

The Mod Manager only takes code that is shared by at least two mods **and** tied to its role: the MODS menu, loading
the mods, Atelier models and the buildings made from them, languages, recipes. A gameplay mechanism of one mod stays in
that mod. Each addition is a separate file, isolated (an error in it turns that feature off, never the MODS menu nor
the game), and costs nothing as long as no mod uses it.

*Français :* le Mod Manager n'accueille que du code partagé par au moins deux mods **et** lié à son rôle (menu MODS,
chargement des mods, modèles de l'Atelier et bâtiments construits à partir d'eux, langues, recettes). Un mécanisme de
gameplay propre à un mod reste dans ce mod. Chaque ajout est un fichier séparé, isolé, sans coût tant qu'aucun mod ne
l'utilise.

## Public API (assembly `mm`)

Reference `CastleStoryFix.ModManager.dll` (assembly name `mm`) and declare the dependency in your manifest.

| Type | Use |
|---|---|
| `CastleStoryFix.ModRecipes` | Recipe settings (above): `Bind`, `Parse`, `ParseTypes`, `Display`, `ToEnglish`, `Find`, `Of`, `Format`, `Tag`, `All`. |
| `CastleStoryFix.ModLang` | Game language: `French`, `Code` ("fr" / "en"), `T(fr, en)`; translated labels from `lang\<code>.json` (above). |
| `CastleStoryFix.ModIcons` | PNG icons from your mod's `icones` folder: `Load(assembly, file[, template])`, `LoadOrExport(...)`, `ModFolder(assembly)`, `FilePath(folder, file)`, `Export(...)`, `Register(assembly, folder)`. |
| `CastleStoryFix.Modeling.ModelReader` | Read Atelier models (`Read`, `Parse`, `Find(workshopFile, modFolder, modFile)`, `InWorkshop`, `InFolder`, `TopLevel`). |
| `CastleStoryFix.Modeling.ModelBuilder` | Build a model under a transform from game pieces (`Build`, `CopyPiece`, `Materials`, `Index`, `ShiftChildren`). |
| `CastleStoryFix.Modeling.MeshMerge` | Merge built pieces into a few meshes (`Merge`). |
| `CastleStoryFix.Modeling.ModelAssets`, `MineralAssets`, `MatLook`, `ModelIO`, `BonePose` | Game piece lookup, materials/colours, JSON format helpers. |
| `CastleStoryFix.Modeling.BuildStages` + `BuildStage`, `StageMode` | Blueprints that build in stages (above): `Register`, `UpdateRecipe`. |
| `CastleStoryFix.Modeling.HotReload` + `ReloadableModel` | Rebuild your placed objects when the player edits a model in the Atelier. |
| `CastleStoryFix.Modeling.ModelReloading` | `Reloading` event, `Key`, `Fingerprint`. |
| `CastleStoryFix.Modeling.AnimTemplates` + `AnimTemplate`, `TemplateKind`, `SceneVariant`, `Actor`, `ClipSpec`, `Transition`, `StartPose`, `SocketSpec`, `SocketProp`, `SocketPose` | (1.31.0) Declare what your mod expects from a Workshop animation: `Register` (in `Awake`; the same `Id` replaces), `All`, `ById`, `ByFile`. The Workshop's Animation mode lists them. `ClipSpec.Optional` / `Fallback` (clip the game plays instead). `Transition.BlendFor`: the blend the game really uses, computed from the To clip as written (`BlendInto`). Socket templates (object held by a bone, placed while the actor plays its own game animations): `Props` (id, asset shown or `ScenePart` of the scene, FR/EN name), `Bone` or `ResolveBone` (known once the game is loaded; `BoneNow()`), `Read` / `Write` / `Auto` (the game's automatic place), `MirrorSecond`, `File`. Main thread only. |
| `CastleStoryFix.Modeling.AnimLibrary` + `AnimSet`, `AnimClipData`, `AnimTrackData`, `AnimKeyData` | (1.31.0) Read a template's animations in game: `Load(templateId)` (CSF_Modeles first, then your folder; file date checked at most every 2 s, call it when needed, not every frame), `Version(templateId)`, `Invalidate`, `Read(path)`, `Norm(name)`. `AnimSet.Clip(name)` (accents and case ignored, first clip of a name; each spelling is normalised once, then its answer, found or not, is remembered: no allocation on repeated lookups), `AnimClipData.Track(target)` (first track of a target), `Piece(id)`, `Sample`, `Wrap`. |
| `CastleStoryFix.Modeling.AnimDoc` + `AnimDocClip`, `AnimDocTrack`, `AnimDocKey` | (1.31.0) The `csf-anim` file as written (version 2 = version 1 + `template`, `templateVersion`): `Parse`, `ToJson`, `Tag(template)`. |
| `CastleStoryFix.Modeling.AnimRules` + `Rule`, `RuleKind`, `RuleContext`, `RuleResult`; `AnimSkeleton`, `AnimFK` | (1.31.0) Checks of a template's rules, on demand only (`Check`), and forward kinematics of a character's bones from a clip (`AnimFK.Pose(t)`, `Positions`). `Rule.Resolve(context)`: bounds computed at check time (return `Copy()` with Limit / At / From / To set). `Rule.Custom(context)` returns a `RuleResult` (FR/EN texts, clip, time) or null. `AnimRules.Num(v, french)`: numbers in the language's form ("0,2" / "0.2"). |

Hot reload example:

```csharp
using CastleStoryFix.Modeling;

var model = new ReloadableModel
{
    Name = "My Tower",
    Log = Logger,
    Reload = () => LoadMyModel(),                 // false: model not found
    ObjectHandle = "MyTowerHandle",               // LuaDriver.Handle of your built objects
    MountObject = go => BuildVisual(go),
    MountBlueprint = (go, steps) => BuildBlueprintVisual(go),
}.Read("my_tower.json", ModIcons.ModFolder(typeof(MyPlugin).Assembly), "my_tower.json");
HotReload.Declare(model);
// when you create an object or a blueprint:
HotReload.MountObject(model, go);
HotReload.MountBlueprint(model, blueprintGo);
```

## License

The Mod Manager is licensed under the GNU LGPL v3 (or later); see `NOTICE`, `COPYING.LESSER` and `COPYING` in its folder.
Your mod may use any license as long as it only uses the public API described here. A changed version of the Mod Manager
must stay under the LGPL and be distributed under another name.
