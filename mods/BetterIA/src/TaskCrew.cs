// Castle Story Fix - Better IA: Bricktrons per task (former "Task Crew Plus" mod, by a friend, merged here).
//  - Window of a selected task: "Bricktrons" column with - / + and "assigned / maximum"
//    (lua\LUI\Menus\GameMenu.lua.append of the Better IA folder). The buttons call Project.AddFreeAgentSlot /
//    RemoveFreeAgentSlot: the game has these functions but does not give them to Lua, so they are added here; they
//    send the game's network commands to the host (CmdAddProjectCapacity / CmdRemoveProjectCapacity).
//  - Bricktrons limit per task: 8 in the game; here "Max Bricktrons per task" (8 by default). The host
//    applies the limit (it runs the commands).
//  - Round task zones: max radius raised to "Max zone radius" (never smaller than the game).
// For Lua: Project.GetTaskCrewCap() and Project.GetTaskZoneCap(), read on every call, and Project.IsGameFrench()
// (language of the tooltips). The caps are read on every call (the buttons follow a setting
// changed in game right away). Military Plus (task bar) uses it for the number of portraits per task, fixed when the
// menu is built (next game load).
using System;
using System.IO;
using Path = System.IO.Path;
using BepInEx;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Legacy;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class TaskCrewModule : MonoBehaviour
    {
        internal static ConfigEntry<int> MaxCrew, MaxZone;
        internal const int GameCrewCap = 8;
        internal static int CrewCap { get { return MaxCrew != null ? Mathf.Clamp(MaxCrew.Value, GameCrewCap, 64) : GameCrewCap; } }
        internal static int ZoneCap { get { return MaxZone != null ? Mathf.Clamp(MaxZone.Value, 16, 256) : 16; } }
        Harmony harmony;

        void Awake()
        {
            ConfigFile cfg = BetterIAPlugin.Cfg;
            MaxCrew = cfg.Bind(ModSettings.Tasks, "Max Bricktrons per task", GameCrewCap,
                new ConfigDescription("Bricktrons at most per task.",
                    new AcceptableValueRange<int>(GameCrewCap, 64), 70, "format:{0} Bricktrons"));
            MaxZone = cfg.Bind(ModSettings.Tasks, "Max zone radius", 64,
                new ConfigDescription("Max radius of a round task zone.",
                    new AcceptableValueRange<int>(16, 256), 80, "format:{0} blocks"));
            ImportOldSettings();

            harmony = new Harmony("castlestoryfix.betteria.taches");
            Try(() => harmony.Patch(AccessTools.PropertySetter(typeof(Project), "MaximumCrewSize"), prefix: new HarmonyMethod(typeof(TaskCrewModule), "CrewSizePrefix")), "Bricktrons limit per task");
            Try(() => harmony.Patch(AccessTools.PropertySetter(typeof(Beacon), "radius"), prefix: new HarmonyMethod(typeof(TaskCrewModule), "BeaconRadiusPrefix")), "zone radius (beacon)");
            Try(() => harmony.Patch(AccessTools.Method(typeof(CircleDrag), "ComputeRadius", new[] { typeof(Vector3) }), postfix: new HarmonyMethod(typeof(TaskCrewModule), "ComputeRadiusPostfix")), "zone radius (drag)");
            Try(() => harmony.Patch(AccessTools.Method(typeof(Project), "RegisterClass"), postfix: new HarmonyMethod(typeof(TaskCrewModule), "RegisterClassPostfix")), "Lua functions");
        }

        void OnDestroy() { try { if (harmony != null) harmony.UnpatchSelf(); } catch { } }

        static void Try(Action a, string what)
        {
            try { a(); }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Tasks: " + what + " not hooked (" + e.Message + ")"); }
        }

        // Settings of the former separate mod (castlestoryfix.taskcrewplus.cfg), imported once if Better IA's
        // are still at their defaults. The old default count (32) is not imported. The keys and the marker file
        // name below are those of the old files: kept as is.
        static void ImportOldSettings()
        {
            try
            {
                string mark = Path.Combine(Paths.ConfigPath, "castlestoryfix.betteria.taches-repris");
                string old = Path.Combine(Paths.ConfigPath, "castlestoryfix.taskcrewplus.cfg");
                if (File.Exists(mark) || !File.Exists(old)) return;
                foreach (string raw in File.ReadAllLines(old))
                {
                    int eq = raw.IndexOf('=');
                    if (raw.TrimStart().StartsWith("#") || eq < 0) continue;
                    string key = raw.Substring(0, eq).Trim(), val = raw.Substring(eq + 1).Trim();
                    int n;
                    if (!int.TryParse(val, out n)) continue;
                    if ((key == "Bricktrons max par tâche" || key == "MaxCrewSize") && n != 32 && MaxCrew.Value == GameCrewCap) MaxCrew.Value = Mathf.Clamp(n, GameCrewCap, 64);
                    if ((key == "Rayon max des zones" || key == "MaxZoneRadius") && MaxZone.Value == 64) MaxZone.Value = Mathf.Clamp(n, 16, 256);
                }
                File.WriteAllText(mark, "Task Crew Plus settings imported into Better IA.");
                BetterIAPlugin.Log.LogInfo("Tasks: settings of the former Task Crew Plus mod imported");
            }
            catch { }
        }

        // The game clamps to 0..8; here 0..CrewCap. (private game field injected by Harmony)
        static bool CrewSizePrefix(int value, WorkForceProvider ___workforceProvider)
        {
            try
            {
                if (___workforceProvider == null) return true;
                ___workforceProvider.MaxPopulation = Mathf.Clamp(value, 0, CrewCap);
                return false;
            }
            catch { return true; }
        }

        static void BeaconRadiusPrefix(Beacon __instance)
        {
            try { if (__instance.MaxRadius < ZoneCap) __instance.MaxRadius = ZoneCap; } catch { }
        }

        // Same computation as the game (clamped distance), with a raised maximum.
        static void ComputeRadiusPostfix(CircleDrag __instance, Vector3 pos, ref float __result)
        {
            try { __result = Mathf.Clamp(Vector3.Distance(__instance.transform.position, pos), 1f, Mathf.Max(__instance.maxRadius, ZoneCap)); }
            catch { }
        }

        // Same code as the game's Project.lua_AddFreeAgentSlot / lua_RemoveFreeAgentSlot: command sent to the host.
        static DynValue SendCapacity(CallbackArguments a, string name, bool add)
        {
            try
            {
                GameObject go = Brix.Lua.CallbackArgumentExtensions.AsGameObject(a, 0, name, false);
                Brix.Game.User u = Brix.Game.User.LocalUser;
                var g = go != null && u != null ? u.GetComponent<Brix.Game.Network.UNetGroupe>() : null;
                if (g != null) { if (add) g.CallCmdAddProjectCapacity(go); else g.CallCmdRemoveProjectCapacity(go); }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Tasks: " + name + " failed (" + e.Message + ")"); }
            return DynValue.Void;
        }

        // separate method: an older Mod Manager without ModLang only fails here (caught by the caller)
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool IsFrench() { return ModLang.French; }

        static void RegisterClassPostfix(Script script)
        {
            try
            {
                DynValue p = script.Globals.Get("Project");
                if (p.Type != DataType.Table) return;
                // present in the game (Project.lua_AddFreeAgentSlot...) but never given to Lua: added if missing
                if (p.Table.Get("AddFreeAgentSlot").IsNil()) p.Table["AddFreeAgentSlot"] = DynValue.NewCallback((c, a) => SendCapacity(a, "AddFreeAgentSlot", true));
                if (p.Table.Get("RemoveFreeAgentSlot").IsNil()) p.Table["RemoveFreeAgentSlot"] = DynValue.NewCallback((c, a) => SendCapacity(a, "RemoveFreeAgentSlot", false));
                p.Table["GetTaskCrewCap"] = DynValue.NewCallback((c, a) => DynValue.NewNumber(CrewCap));
                p.Table["GetTaskZoneCap"] = DynValue.NewCallback((c, a) => DynValue.NewNumber(ZoneCap));
                // display language for the Lua tooltips (lua\LUI\Data\Data_Article.lua.append), read like the Mod Manager
                p.Table["IsGameFrench"] = DynValue.NewCallback((c, a) => { bool fr = true; try { fr = IsFrench(); } catch { } return DynValue.NewBoolean(fr); });
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Tasks: Lua functions not added (" + e.Message + ")"); }
        }
    }
}
