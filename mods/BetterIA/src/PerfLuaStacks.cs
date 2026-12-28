// Castle Story Fix - Better IA : smaller Lua call stacks (Performance)
//
// Each MoonSharp Lua processor (one per script, plus one per Lua coroutine created) reserves its call stack in
// advance: a fixed array of 131,072 CallStackItem slots (a structure of about 120 bytes), ~15 MB, never given back
// while the processor lives. Measured in a game (memory census): 4 arrays, 60 MB kept, which every memory cleanup must
// walk; and each Lua coroutine created allocates a new one.
// Here: the Processor constructors create this stack with 16,384 slots (~2 MB), i.e. at most 16,384 nested Lua calls,
// far beyond what the game's scripts do (a few dozen). The value stack (DynValue, 8-byte references) is not touched.
// Taken into account when the game starts (processors already created keep their stack).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLuaStacksModule : MonoBehaviour
    {
        const int Original = 131072, Wanted = 16384;
        static ConfigEntry<bool> active;
        static int replaced;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            Refresh();
        }

        // End of Awake and "Refresh" button (outside a game): transpiler set if the optimizations are on, removed
        // otherwise (applies to Lua machines created afterwards). Nothing during a game.
        internal void Refresh()
        {
            if (!active.Value)
            {
                if (harmony != null) { try { harmony.UnpatchSelf(); } catch { } harmony = null; BetterIAPlugin.Log.LogInfo("Smaller Lua call stacks: removed"); }
                return;
            }
            if (harmony != null) return;   // already set
            try
            {
                Type proc = AccessTools.TypeByName("MoonSharp.Interpreter.Execution.VM.Processor");
                if (proc == null) throw new Exception("Processor not found");
                harmony = new Harmony("castlestoryfix.betteria.perf.pileslua");
                var tr = new HarmonyMethod(typeof(PerfLuaStacksModule), "Transpiler");
                int n = 0;
                foreach (ConstructorInfo c in proc.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    try { harmony.Patch(c, transpiler: tr); n++; }
                    catch (Exception e) { BetterIAPlugin.Log.LogWarning("Lua call stacks: constructor not changed (" + e.Message + ")"); }
                }
                BetterIAPlugin.Log.LogInfo("Smaller Lua call stacks: " + replaced + " stack(s) cut from " + Original + " to " + Wanted + " slots in " + n + " constructor(s)");
            }
            catch (Exception e)
            {
                try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Smaller Lua call stacks: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            for (int i = 0; i + 1 < list.Count; i++)
            {
                CodeInstruction a = list[i], b = list[i + 1];
                if (a.opcode != OpCodes.Ldc_I4 || !(a.operand is int) || (int)a.operand != Original) continue;
                var ctor = b.operand as ConstructorInfo;
                if (b.opcode != OpCodes.Newobj || ctor == null) continue;
                Type t = ctor.DeclaringType;
                if (t == null || !t.IsGenericType || !t.Name.StartsWith("FastStack", StringComparison.Ordinal)) continue;
                Type[] g = t.GetGenericArguments();
                if (g.Length != 1 || g[0].Name != "CallStackItem") continue;
                a.operand = Wanted;
                replaced++;
            }
            return list;
        }
    }
}
