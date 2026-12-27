Castle Story - Mod Manager 1.29.2 (from Castle Story Fix)
==========================================================

Adds a MODS button to the main menu of Castle Story: every BepInEx mod with its settings, enable/disable,
dependency checks, install from a .zip, and settings reapplied without restarting. Thunderstore / r2modman
packages work too. The menu follows the game language (French or English). Updates of the installed mods are announced in the menu.

INSTALL
  1. Extract the whole zip (right-click > Extract All).
  2. Run Install.bat. It finds the game (Steam), installs BepInEx 5.4.23.3 if needed and the Mod Manager in
     BepInEx\plugins\CastleStoryFix\ModManager. No game file is modified; saves and other mods are not touched.
  3. Start Castle Story: MODS button in the main menu.

ADD A MOD
  MODS > Add (.zip), or drop the .zip in BepInEx\mods-to-install and click Refresh (or restart the game).
  A mod is code run by the game: only install mods from trusted sources.

UNINSTALL
  Run Uninstall.bat: Mod Manager only, or Mod Manager and the whole BepInEx folder.

FOR MODDERS
  mods\ModManager\MODDING.md (manifest, settings, Refresh(), Lua overrides, Thunderstore, public API).

LICENSES
  Mod Manager: GNU LGPL v3 or later (mods\ModManager\NOTICE, COPYING.LESSER, COPYING).
  Mod loader (installer\bepinex, official files, unmodified):
    BepInEx 5.4.23.3       LGPL 2.1   https://github.com/BepInEx/BepInEx
    UnityDoorstop 4.4.0    LGPL 2.1   https://github.com/NeighTools/UnityDoorstop
    HarmonyX               MIT        https://github.com/BepInEx/HarmonyX
    MonoMod                MIT        https://github.com/MonoMod/MonoMod
    Mono.Cecil             MIT        https://github.com/jbevain/cecil
  Castle Story is a trademark of Sauropod Studio. This mod is not official.
