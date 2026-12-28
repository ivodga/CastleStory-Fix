# Castle Story Fix – Better IA

Smarter workers and archers, and a smoother game, for [Castle Story](https://store.steampowered.com/app/227860/Castle_Story/),
built on [BepInEx 5](https://github.com/BepInEx/BepInEx).

- **Hive mind**: building sites and the other tasks (quarries, levelling, tunnels, harvests) are dispatched centrally,
  so workers stop crowding the same block and walking back and forth.
- **Alarm**: at the call to arms, workers drop their load on the spot and run straight to the rack.
- **Archers**: arrows leave from the aim point, and archers can hold position and shoot without moving.
- **Tasks**: more Bricktrons per task (`-` / `+` in the task window) and larger round task zones.
- **Repair** also repairs damaged structures; no rubble from explosions; chain explosions spread over several frames.
- **Performance**: dozens of fixes for game code that wastes time or memory (labels, Lua engine, UI layout,
  lanterns, sounds, targeting…), adjustable shadows, fast loading, a free memory margin during a game.
- Settings in the [Mod Manager](../ModManager) menu (**MODS**), English and French, following the game's language.

*Français :* ouvriers et archers plus malins, jeu plus fluide : répartition centrale des chantiers et des tâches,
alarme qui fait lâcher la charge sur place, archers qui tirent sans bouger, plus de Bricktrons par tâche, réparation des structures, et de nombreuses
optimisations. Réglages dans le menu **MODS**.

## Requirements

- Castle Story (Steam), BepInEx 5.4.
- [Castle Story Fix – Mod Manager](../ModManager) 1.27.0 or later (Lua scripts added to the game, translated labels).

## Install

Download `CastleStoryFix-BetterIA.zip` from the [latest release](../../releases/latest) and add it with
**MODS > Add (.zip)**, or extract it into `BepInEx\plugins\CastleStoryFix\BetterIA`.

## Build

The sources compile with the Mono C# compiler (`mcs`, `-langversion:experimental`, target .NET 3.5) against the game's
`Castle Story_Data\Managed` assemblies, `BepInEx\core` (BepInEx, 0Harmony) and `CastleStoryFix.ModManager.dll`.
Compile the files **in the order of `src/files.txt`** (another order changes compiler-generated names, so the DLL is
no longer byte-identical to the release). The assembly must be named `CastleStoryFix.BetterIA`. The `lua` and `lang`
folders go next to the DLL.

## License

GNU LGPL v3 or later, see [NOTICE](NOTICE), [COPYING.LESSER](COPYING.LESSER) and [COPYING](COPYING).
