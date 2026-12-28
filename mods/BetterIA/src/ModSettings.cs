// Castle Story Fix - Better IA : shared settings (1.38.0).
// The old one-by-one settings are merged:
//  - "Optimizations" (Performance): every switchable optimization (old "Performances" and "Chargement" sections);
//    each module keeps its code and reads this setting instead of its own;
//  - "HiveMind" (Workers): block dispatch, one worker per block, blocks to dig, quarries, levelling, tunnels,
//    harvests, repairs, cleanup (all on before);
//  - "Alarm" (Workers): former "Tout lâcher à l’alarme"; ProgressionRework also reads this setting for its
//    alarm equipment (AlarmeReglage.cs of ProgressionRework);
//  - "Shoot without moving" (Archers): also on buildings (former separate setting, on).
// Bound on first use (modules' Awake); the file is read again by BepInEx, the same objects serve everyone.
// 1.40.0: keys in English (the .cfg identifiers); the French keys of the player's file are carried over once
// (CfgMigration.Run). Displayed names and descriptions follow the game language (lang/fr.json).
using BepInEx.Configuration;

namespace CastleStoryFix
{
    internal static class ModSettings
    {
        internal const string Performance = "Performance", Workers = "Workers", Archers = "Archers", Tasks = "Tasks";

        static ConfigEntry<bool> perf, hiveMind, alarm, gcTweaks;
        static ConfigEntry<int> memoryMargin;

        internal static ConfigEntry<bool> Perf
        {
            get
            {
                if (perf == null)
                    perf = BetterIAPlugin.Cfg.Bind(Performance, "Optimizations", true,
                        new ConfigDescription("Every optimization of the mod.", null, 100));
                return perf;
            }
        }

        // 1.40.2: the two changes of the garbage collector's own code and values (mono.dll) get a setting of their own,
        // OFF by default: "finalizer collections removed" (1.32.0) and "spaced collections" (1.29.5). The identical
        // mono.dll crashes in the finalizer thread (leaving a game) only appear from 1.32.x on (crash reports of 20, 21,
        // 26 and 27 December 2026, Better IA 1.32.1 to 1.40.0). Off: the game's values (500, 3).
        internal static ConfigEntry<bool> GcTweaks
        {
            get
            {
                if (gcTweaks == null)
                    gcTweaks = BetterIAPlugin.Cfg.Bind(Performance, "Garbage collector tweaks", false,
                        new ConfigDescription("Experimental: fewer memory cleanups (changes the engine's values). Suspected of crashes when leaving a game.", null, 99));
                return gcTweaks;
            }
        }

        // 1.41.0: free room kept in the managed heap during a game (MemoryMargin.cs). -1 = automatic (from the PC's RAM),
        // 0 = off. Only ordinary allocations, nothing written in mono.dll.
        internal static ConfigEntry<int> MemoryMargin
        {
            get
            {
                if (memoryMargin == null)
                    memoryMargin = BetterIAPlugin.Cfg.Bind(Performance, "Memory margin", -1,
                        new ConfigDescription("Free memory kept ready during a game, fewer cleanups. -1 = automatic, 0 = off.",
                            new AcceptableValueRange<int>(-1, 512), "format:{0} MB", 98));
                return memoryMargin;
            }
        }

        internal static ConfigEntry<bool> HiveMind
        {
            get
            {
                if (hiveMind == null)
                {
                    hiveMind = BetterIAPlugin.Cfg.Bind(Workers, "HiveMind", true,
                        new ConfigDescription("Each worker gets a task of its own, no duplicates.", null, 10));
                    CfgRename.From(BetterIAPlugin.Cfg, "Ouvriers", "Répartition des blocs", hiveMind);   // once (old line removed)
                }
                return hiveMind;
            }
        }

        internal static ConfigEntry<bool> Alarm
        {
            get
            {
                if (alarm == null)
                {
                    alarm = BetterIAPlugin.Cfg.Bind(Workers, "Alarm", true,
                        new ConfigDescription("On the alarm, drop everything and gear up nearby.", null, 20));
                    CfgRename.From(BetterIAPlugin.Cfg, "Ouvriers", "Tout lâcher à l’alarme", alarm);
                }
                return alarm;
            }
        }

        // Hot reload of the mod (new ConfigFile): settings bound again.
        internal static void Forget() { perf = hiveMind = alarm = gcTweaks = null; memoryMargin = null; }

        // old merged settings: erased from the file (after every Bind). Old keys stay in French: they are the ones
        // written in players' files.
        internal static void Cleanup(ConfigFile cfg)
        {
            CfgRename.Drop(cfg, "Ouvriers", "Répartition des blocs", "Un seul ouvrier par bloc", "Répartir aussi les blocs à creuser",
                "Tout lâcher à l’alarme", "Répartir les carrières", "Répartir les aplanissements", "Répartir les tunnels",
                "Répartir les récoltes", "Répartir les réparations", "Répartir le nettoyage");
            CfgRename.Drop(cfg, "Archers", "Tirer sans bouger sur les bâtiments");
            CfgRename.Drop(cfg, "Explosions", "Poussières de pierre par image");
            CfgRename.Drop(cfg, "Tâches", "Réparer les structures");
            CfgRename.Drop(cfg, "Chargement", "Menus construits une seule fois", "Scripts Lua compilés une seule fois", "Mémoire Lua allégée");
            CfgRename.Drop(cfg, "Performances",
                "Nettoyage de secours de la mémoire", "Dernier nettoyage avant manque de mémoire", "Nettoyages de la mémoire espacés",
                "Menu des chantiers regroupé", "Suivi des animations allégé", "Calcul de visibilité inutile retiré",
                "Coups sur le terrain sans redessin", "Blocs abîmés redessinés au changement d’aspect", "Boussoles sans création inutile",
                "Sons d’ambiance allégés", "Objets de dessin des blocs nettoyés", "Étiquettes des unités allégées",
                "Mise en page de l’interface allégée", "Nuages lointains tournés par un seul script", "Ciblage des tireurs allégé",
                "Vision des factions allégée", "Réserve des valeurs Lua ajustée", "Tables Lua libérées plus tôt",
                "Position des sons allégée", "Menus des établis rafraîchis une fois par sélection",
                "Boutons de tâche rafraîchis une fois par changement d’outil", "Navigation sans texte de débogage",
                "Contours sans maillage perdu", "Liste des outils rendue pendant la pose", "Mémoire Harmony libérée",
                "Piles d’appels Lua plus petites", "Animateurs vides éteints", "Première sauvegarde préparée",
                "Ateliers sans arbre reconstruit", "Caméra principale cherchée une fois par image",
                "Animateur des étiquettes cachées éteint", "Éléments d’interface recalés une fois de moins",
                "Avertissements en rafale du journal coupés", "Détail de la végétation à cadence fixe", "Lucioles allégées",
                "Noms des unités plus lus pour le journal éteint", "Lanternes et torches allégées",
                "Gemme des pylônes sentinelles plus tournée hors de l’écran", "Texte des balises de tâche allégé",
                "Étiquettes cachées retirées du dessin", "Position des étiquettes écrite si elle change",
                "Descriptions des menus libérées après construction", "Dossier des objets créés vérifié une fois");
        }
    }
}
