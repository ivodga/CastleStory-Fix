# Castle Story Fix – Workshop (Atelier)

An in-game **3D model and animation editor** for [Castle Story](https://store.steampowered.com/app/227860/Castle_Story/),
built on [BepInEx 5](https://github.com/BepInEx/BepInEx). Open it from the main menu (**ATELIER** button).

![A model in the Workshop: the Colossus](docs/images/workshop-colossus.png)

- Assemble models from the game's own meshes (catalogue on the left): place, rotate, resize, group, recolour.
- Character bones: attach parts to a Bricktron's or an enemy's bones, so they follow the animation.
- Animation mode by templates: each mod declares what it expects (scene, actors, clips, transitions, rules, held
  objects); the Workshop shows the expected clips, warns when a rule is broken, previews transitions as played in game,
  and copies and pastes keys, bones and poses. A free model is still possible.
- Models are saved as JSON in `BepInEx\CSF_Modeles\` (`+Z` = front, 1 = one block), where the Castle Story Fix mods
  read them back. With the [Mod Manager](../ModManager), *Refresh* reloads a model in game without restarting.
- Capture mode for screenshots (**F1** or *Capture*): the interface and the grid disappear, only the model (and in
  Animation mode its scene and actors) stays on screen; a small button at the top left, or F1, brings it all back.
- English and French, following the game's language.

*Français :* éditeur de modèles 3D et d'animations dans le jeu (bouton **ATELIER** du menu principal). Les modèles
sont faits avec les pièces du jeu et enregistrés en JSON dans `BepInEx\CSF_Modeles\`, où les mods de Castle Story Fix
les relisent. **F1** (ou *Capture*) : mode capture d'écran, seul le modèle reste affiché.

## Screenshots

| | |
|---|---|
| ![The empty Workshop: catalogue of the game's meshes on the left, structure and properties on the right](docs/images/workshop-empty.png) | ![The rally banner and a Bricktron with a hat](docs/images/workshop-banner.png) |
| *The Workshop, empty: the game's meshes on the left, the model's structure and properties on the right.* | *The rally banner (Military Plus) and a Bricktron wearing a hat.* |
| ![The siege shield](docs/images/workshop-siege-shield.png) | ![The battering ram and its crew](docs/images/workshop-battering-ram.png) |
| *The siege shield (Siege Plus), with its operators.* | *The battering ram (Siege Plus) and its six Bricktrons.* |

## Requirements

- Castle Story (Steam), BepInEx 5.4.
- [Castle Story Fix – Mod Manager](../ModManager) 1.31.0 or later (shared model reader, translated labels, animation
  templates).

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
