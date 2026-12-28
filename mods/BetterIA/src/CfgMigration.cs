// Renamed settings: the player's value is carried over under the new name, the old line disappears.
// Called after every Bind (BetterIAPlugin.Awake, once the parts are created).
// Old keys stay as written in players' files (French); 1.40.0: settings moved to English keys.
using BepInEx.Configuration;

namespace CastleStoryFix
{
    internal static class CfgMigration
    {
        internal static void Run(ConfigFile cfg)
        {
            const string P = ModSettings.Performance, W = ModSettings.Workers, A = ModSettings.Archers, T = ModSettings.Tasks;
            // 1.40.0: French keys (1.38-1.39) -> English keys
            CfgRename.Move(cfg, "Performances", "Optimisations", P, "Optimizations");
            CfgRename.Move(cfg, "Performances", "Distance des ombres", P, "Shadow distance");
            CfgRename.Move(cfg, "Performances", "Cascades des ombres", P, "Shadow cascades");
            CfgRename.Move(cfg, "Ouvriers", "HiveMind", W, "HiveMind");
            CfgRename.Move(cfg, "Ouvriers", "Alarme", W, "Alarm");
            CfgRename.Move(cfg, "Archers", "Tirer sans bouger", A, "Shoot without moving");
            CfgRename.Move(cfg, "Tâches", "Nombre maximal de Bricktrons", T, "Max Bricktrons per task");
            CfgRename.Move(cfg, "Tâches", "Rayon maximal des zones", T, "Max zone radius");
            // Workers (old "Hive mind" and "Alarme" sections)
            CfgRename.Move(cfg, "Hive mind", "Répartition des ouvriers", W, "HiveMind");
            CfgRename.Move(cfg, "Hive mind", "Répartition centrale des ouvriers", W, "HiveMind");
            CfgRename.Move(cfg, "Hive mind", "Répartiteur central des ouvriers", W, "HiveMind");
            CfgRename.Move(cfg, "Alarme", "Tout lâcher à l’alarme", W, "Alarm");
            CfgRename.Move(cfg, "Alarme", "Lâcher son chargement dès l’alarme", W, "Alarm");
            // Archers
            CfgRename.Move(cfg, "Archers", "Rester en position pour attaquer", A, "Shoot without moving");
            CfgRename.Move(cfg, "Archers", "Tenir la position en attaquant", A, "Shoot without moving");
            // Tasks
            CfgRename.Move(cfg, "Tâches", "Bricktrons max par tâche", T, "Max Bricktrons per task");
            CfgRename.Move(cfg, "Tâches", "Rayon max des zones", T, "Max zone radius");
        }
    }
}
