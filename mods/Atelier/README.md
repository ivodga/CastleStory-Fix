# Castle Story Fix – Workshop (Atelier)

An in-game **3D model and animation editor** for [Castle Story](https://store.steampowered.com/app/227860/Castle_Story/),
built on [BepInEx 5](https://github.com/BepInEx/BepInEx). Open it from the main menu (**ATELIER** button).

- Assemble models from the game's own meshes (catalogue on the left): place, rotate, resize, group, recolour.
- Character bones: attach parts to a Bricktron's or an enemy's bones, so they follow the animation.
- Animation mode: key poses, playback, copy and paste of poses.
- Models are saved as JSON in `BepInEx\CSF_Modeles\` (`+Z` = front, 1 = one block), where the Castle Story Fix mods
  read them back. With the [Mod Manager](../ModManager), *Refresh* reloads a model in game without restarting.
- English and French, following the game's language.

*Français :* éditeur de modèles 3D et d'animations dans le jeu (bouton **ATELIER** du menu principal). Les modèles
sont faits avec les pièces du jeu et enregistrés en JSON dans `BepInEx\CSF_Modeles\`, où les mods de Castle Story Fix
les relisent.

## Requirements

- Castle Story (Steam), BepInEx 5.4.
- [Castle Story Fix – Mod Manager](../ModManager) 1.27.0 or later (shared model reader, translated labels).

## Install

Download `CastleStoryFix-Atelier.zip` from the [latest release](../../releases/latest) and add it with
**MODS > Add (.zip)**, or extract it into `BepInEx\plugins\CastleStoryFix\Atelier`.

## Build

The sources compile with the Mono C# compiler (`mcs`, `-langversion:experimental`, target .NET 3.5) against the game's
`Castle Story_Data\Managed` assemblies, `BepInEx\core` (BepInEx, 0Harmony) and `CastleStoryFix.ModManager.dll`.
Compile the files **in the order of `src/files.txt`** (another order changes compiler-generated names, so the DLL is
no longer byte-identical to the release). The assembly must be named `CastleStoryFix.Atelier`.

## License

GNU LGPL v3 or later, see [NOTICE](NOTICE), [COPYING.LESSER](COPYING.LESSER) and [COPYING](COPYING).
