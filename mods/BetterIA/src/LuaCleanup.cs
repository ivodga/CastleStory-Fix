// Castle Story Fix - Better IA : Lua engine lists cleared of dead objects
//
// The game's Lua engine records every Lua table and function created in two lists (Script._childTables,
// Script._childClosures), through a "weak reference", to be able to invalidate them if the engine is stopped. But it
// never removes the objects that died since: measured after a single game load, 1.27 million references for 386,000
// objects still alive, and the list grows with each table the game's Lua creates, as long as the game lasts. Each
// memory cleanup must walk all these references again: the longer the game, the longer the freezes.
// Here: right after each memory cleanup (that is when objects disappear), the references to dead objects are removed
// from both lists. A dead reference is useless: stopping the Lua engine (the only reader of these lists) already skips
// them. The lists are only read and written by the game's main thread, like this module.
// Part of the "Optimizations" setting.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class LuaCleanupModule : MonoBehaviour
    {
        const int MinCount = 20000; // below that, the walk is not worth it

        static ConfigEntry<bool> active;
        static readonly List<WeakReference> scripts = new List<WeakReference>();
        static FieldInfo closuresField, tablesField;
        static readonly Predicate<WeakReference> dead = w => w == null || !w.IsAlive;
        static int lastGc = -1;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.luamenage");
            try
            {
                closuresField = AccessTools.Field(typeof(Script), "_childClosures");
                tablesField = AccessTools.Field(typeof(Script), "_childTables");
                if (closuresField == null || tablesField == null || closuresField.FieldType != typeof(List<WeakReference>) || tablesField.FieldType != typeof(List<WeakReference>))
                    throw new Exception("Lua engine different from the expected one");
                int n = 0;
                var post = new HarmonyMethod(typeof(LuaCleanupModule), "ScriptCreated");
                foreach (ConstructorInfo c in typeof(Script).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    harmony.Patch(c, postfix: post);
                    n++;
                }
                if (n == 0) throw new Exception("Lua engine constructor not found");
                BetterIAPlugin.Log.LogInfo("Lighter Lua memory: ready");
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                closuresField = tablesField = null;
                BetterIAPlugin.Log.LogWarning("Lighter Lua memory: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            scripts.Clear();
        }

        // A constructor may call another one: the same engine is recorded only once.
        static void ScriptCreated(Script __instance)
        {
            try
            {
                for (int i = scripts.Count - 1; i >= 0; i--)
                {
                    object t = scripts[i].Target;
                    if (t == null) scripts.RemoveAt(i);
                    else if (ReferenceEquals(t, __instance)) return;
                }
                scripts.Add(new WeakReference(__instance));
            }
            catch { }
        }

        static void Prune(List<WeakReference> list)
        {
            if (list == null || list.Count < MinCount) return;
            list.RemoveAll(dead);
            if (list.Capacity > 4096 && list.Count < list.Capacity / 4) list.TrimExcess(); // gives back the room of removed references
        }

        void Update()
        {
            if (closuresField == null || active == null || !active.Value) return;
            int gc = GC.CollectionCount(0);
            if (gc == lastGc) return; // nothing died since the last pass
            lastGc = gc;
            try
            {
                for (int i = scripts.Count - 1; i >= 0; i--)
                {
                    Script s = scripts[i].Target as Script;
                    if (s == null) { scripts.RemoveAt(i); continue; }
                    Prune(closuresField.GetValue(s) as List<WeakReference>);
                    Prune(tablesField.GetValue(s) as List<WeakReference>);
                }
            }
            catch (Exception e)
            {
                closuresField = null; // stop: game behaviour
                BetterIAPlugin.Log.LogWarning("Lighter Lua memory: stopped (" + e.Message + ")");
            }
        }
    }
}
