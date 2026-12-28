// Castle Story Fix - Atelier: settings (Mods menu) and carry-over of the old names.
using BepInEx.Configuration;

namespace CastleStoryFix
{
    internal static class Settings
    {
        internal static ConfigEntry<int> UiScale;

        internal static void Bind(ConfigFile cfg)
        {
            UiScale = cfg.Bind("Interface", "Size", 0, new ConfigDescription(
                "Interface size (0: automatic).",
                new AcceptableValueRange<int>(0, 250), "format:{0} %", 10));

            // old names: "Taille" (up to 1.10.2), "Atelier" / "Taille interface" (up to 1.5.5)
            CfgRename.From(cfg, "Interface", "Taille", UiScale);
            CfgRename.From(cfg, "Atelier", "Taille interface", UiScale);
        }
    }
}
