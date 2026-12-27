# Castle Story Fix – Mod Manager

An in-game **MODS** menu for [Castle Story](https://store.steampowered.com/app/227860/Castle_Story/), built on
[BepInEx 5](https://github.com/BepInEx/BepInEx). It lists every installed mod, shows its settings, checks
dependencies, turns mods on and off, imports new mods from a `.zip`, and reapplies settings without restarting
the game.

![The MODS menu](docs/images/mods-menu.png)

## Features

- **Every BepInEx mod, automatically.** Any BepInEx 5 plugin shows up in the menu with its settings, grouped by
  section. No extra work needed from mod authors.
- **Mod sheet.** Version, author, description, dependencies (✓ present, – optional and missing, ✗ required and
  missing) and an optional preview picture, in a column styled like the game's own menus.
- **On and off with a double-click.** The list says when the change takes effect: right away, on *Refresh*, or on
  the next launch.
- **Search** by mod name or author.
- **Refresh without restarting.** Settings, Lua files and models are reloaded, and every mod that declares
  `Refresh()` reapplies its settings. Nothing runs during a match.
- **Add mods from a `.zip`**, with path checks, a backup of the previous version and automatic rollback on error.
- **Dependency and conflict checks**, with minimum versions, shown before you start a game.
- **Thunderstore packages** (r2modman, Gale) are recognised: their manifest, icon and README are used.
- **Updates from GitHub:** mods that name their repository are checked once per launch; an *Update* button installs the
  new release. Only the GitHub API is contacted, nothing else is sent.
- **Multiplayer check:** players are told when their mods do not match the host's.
- English and French, following the game's language.

## Install

1. Download the latest `CastleStoryFix_ModManager.zip` from the Releases page.
2. Unpack it **outside** the game folder (for example on the Desktop).
3. Close the game and run `Install.bat`. It finds Castle Story through Steam, installs BepInEx 5.4 if it is missing,
   then the Mod Manager. Run `Uninstall.bat` to remove it.
4. Start the game: the **MODS** button is in the main menu.

The full Castle Story Fix modpack already includes the Mod Manager.

## For mod authors

Your mod works without any change. To add a description, dependencies, a preview picture or settings that apply on
*Refresh*, see **[MODDING.md](MODDING.md)**. To build the Mod Manager from source, see **[BUILDING.md](BUILDING.md)**.

> Mods are code that runs on your computer with the game's rights. Install only mods from authors you trust,
> preferably open source and downloaded from their official page.

## License

The Mod Manager is free software under the **GNU LGPL v3** (or any later version): changed versions must stay open
source under the LGPL and use another name; mods that only use its public API may use any license. See
[NOTICE](NOTICE), [COPYING.LESSER](COPYING.LESSER) and [COPYING](COPYING).

Castle Story belongs to Sauropod Studio. This project is not affiliated with Sauropod Studio and contains none of
the game's files or code.
