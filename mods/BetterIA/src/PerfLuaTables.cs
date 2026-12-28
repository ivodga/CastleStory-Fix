// Castle Story Fix - Better IA : Lua tables freed without finalizer (Performance)
//
// Every table of the Lua engine (MoonSharp.Interpreter.Table) has a finalizer. With the game's garbage collector
// (Boehm), a dead finalizable object is not freed by the cleanup that finds it: it is marked again with everything it
// holds, waits for its finalizer, and is only freed at the next cleanup (a dead table held by another dead table even
// waits one more cleanup). The game's Lua throws away tens of thousands of tables between two cleanups: as much memory
// kept and walked for nothing.
// That finalizer (Table.Finalize -> _Kill) only empties the table's lists and sets its fields to null: nothing outside
// the table. A dead table is no longer read by anyone (the weak references of Script._childTables are cleared by the
// garbage collector as soon as it is dead, with or without finalizer).
// Here: GC.SuppressFinalize right after construction (postfix of Table(Script), which every constructor goes
// through). A dead table is freed at the first cleanup. Table.Kill, called by the game, works as before (it does not
// go through the finalizer). Setting off: new tables keep their finalizer.
using System;
using BepInEx.Configuration;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLuaTablesModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.tableslua");
            try
            {
                var ctor = AccessTools.Constructor(typeof(Table), new[] { typeof(Script) });
                if (ctor == null) throw new Exception("constructor Table(Script) not found");
                if (AccessTools.DeclaredMethod(typeof(Table), "Finalize") == null) throw new Exception("Table finalizer not found");
                harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(PerfLuaTablesModule), "CtorPostfix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lua tables freed earlier: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void CtorPostfix(Table __instance)
        {
            if (active.Value) GC.SuppressFinalize(__instance);
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
