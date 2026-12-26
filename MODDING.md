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
  "description": "One short line (max ~50 characters).",
  "details": "Optional longer text for the mod sheet.",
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
| `description` | Short line under the name. `details` (optional) replaces it in the mod sheet. |
| `assembly` | Main DLL of the mod. |
| `order` | Optional. Position in the MODS list, ascending; mods without it come after, by name. |
| `website` | Optional. Project page. |
| `requires` | Mods yours cannot run without. `version` = minimum version. |
| `optional` | Mods that add something to yours. Missing ones are only listed. |
| `conflicts` | Mods that must not be installed together with yours (only shown when installed). |
| `multiplayer` | `"shared"` (default): every player must have the same version. `"local"`: client-side only, not compared. |

A dependency entry has `id` (required), `version` (minimum, optional), `name` and `reason` (shown to the player).

## Settings

Use normal BepInEx config entries (`Config.Bind`). Each config section becomes a collapsible group on your mod page.
Keep descriptions short (one sentence); the default value is appended automatically.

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

## Thunderstore packages

Packages made for Thunderstore / r2modman work without changes. A `manifest.json` with `version_number` is read as a
Thunderstore manifest:

- `name` (underscores shown as spaces), `version_number`, `description`, `website_url`;
- `dependencies` (`"Author-Name-1.2.3"`) become required mods with a minimum version; `BepInEx-BepInExPack` is ignored;
- the package id is its folder name (`plugins\Author-Name\`, as r2modman installs it); once plugins are loaded, the
  package is linked to the BepInEx plugin whose DLL is in that folder, so its settings, switch and dependencies are one mod;
- `icon.png` is used as the picture when there is no `preview.png`; `README.md` becomes the long text of the mod sheet.

## Lua overrides

Files under `lua\` mirror the game's `Info\Lua` folder, without touching the game:

- `lua\<path>` replaces the game file;
- `lua\<path>.append` is inserted into the game file just before its final `return`.

## Public API (assembly `mm`)

Reference `CastleStoryFix.ModManager.dll` (assembly name `mm`) and declare the dependency in your manifest.

| Type | Use |
|---|---|
| `CastleStoryFix.ModIcons` | PNG icons from your mod's `icones` folder: `Load(assembly, file[, template])`, `LoadOrExport(...)`, `ModFolder(assembly)`, `FilePath(folder, file)`, `Export(...)`, `Register(assembly, folder)`. |
| `CastleStoryFix.Modeling.ModelReader` | Read Atelier models (`Read`, `Parse`, `Find(workshopFile, modFolder, modFile)`, `InWorkshop`, `InFolder`, `TopLevel`). |
| `CastleStoryFix.Modeling.ModelBuilder` | Build a model under a transform from game pieces (`Build`, `CopyPiece`, `Materials`, `Index`, `ShiftChildren`). |
| `CastleStoryFix.Modeling.MeshMerge` | Merge built pieces into a few meshes (`Merge`). |
| `CastleStoryFix.Modeling.ModelAssets`, `MineralAssets`, `MatLook`, `ModelIO`, `BonePose` | Game piece lookup, materials/colours, JSON format helpers. |
| `CastleStoryFix.Modeling.HotReload` + `ReloadableModel` | Rebuild your placed objects when the player edits a model in the Atelier. |
| `CastleStoryFix.Modeling.ModelReloading` | `Reloading` event, `Key`, `Fingerprint`. |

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
