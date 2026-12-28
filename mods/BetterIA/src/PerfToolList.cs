// Castle Story Fix - Better IA: tool list returned to the pool while placing (Performance)
//
// Picking.SelectActivePickers (Brix/Input/Picking.cs:377-390), called every frame (Picking.Update) and 20 times per
// second (BrixSlowUpdate), takes a list from CollectionPool (ToPooledList) but only returns it in the
// "no forced tool" branch. While placing blueprints, structures, zones... (AddOverridePicker returns true), the
// list is lost: a new List<Picker> (and its array) per pass, for the garbage collector.
// Here: right after AddOverridePicker, if it returned true, the list is returned to the pool (CollectionPool.Dispose,
// exactly what the other branch does). The method ends right after (ret): the list is no longer used;
// pickersToSetActive gets the forced tool, never the list; AddPieMenuPicker and AddOverridePicker do not keep it.
// Same active tools, same target. Setting off: list lost as in the game.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using Brix.Input;
using Brix.Utils;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfToolListModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static bool on;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            harmony = new Harmony("castlestoryfix.betteria.perf.listeoutils");
            try
            {
                harmony.Patch(Fields.Need(typeof(Picking), "SelectActivePickers"),
                    transpiler: new HarmonyMethod(typeof(PerfToolListModule), "Transpiler"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Tool list returned while placing: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void Update()
        {
            on = active != null && active.Value;
        }

        void OnDestroy()
        {
            on = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        static CodeInstruction LdlocOf(CodeInstruction st)
        {
            OpCode op = st.opcode;
            if (op == OpCodes.Stloc_0) return new CodeInstruction(OpCodes.Ldloc_0);
            if (op == OpCodes.Stloc_1) return new CodeInstruction(OpCodes.Ldloc_1);
            if (op == OpCodes.Stloc_2) return new CodeInstruction(OpCodes.Ldloc_2);
            if (op == OpCodes.Stloc_3) return new CodeInstruction(OpCodes.Ldloc_3);
            if (op == OpCodes.Stloc_S) return new CodeInstruction(OpCodes.Ldloc_S, st.operand);
            if (op == OpCodes.Stloc) return new CodeInstruction(OpCodes.Ldloc, st.operand);
            return null;
        }

        // True if the branch after AddOverridePicker ends the method when it returned true:
        // "brfalse next ; ret" (game IL) or "brtrue end" where end is a ret.
        static bool EndsAfterTrue(List<CodeInstruction> list, int j)
        {
            OpCode op = list[j].opcode;
            if (op == OpCodes.Brfalse || op == OpCodes.Brfalse_S)
                return j + 1 < list.Count && list[j + 1].opcode == OpCodes.Ret;
            if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S)
            {
                if (!(list[j].operand is Label)) return false;
                Label l = (Label)list[j].operand;
                for (int k = 0; k < list.Count; k++)
                    if (list[k].labels.Contains(l)) return list[k].opcode == OpCodes.Ret;
            }
            return false;
        }

        // Inserts "ldloc list ; call Return(bool, List<Picker>)" between "call AddOverridePicker" and its branch
        // (game IL: call AddOverridePicker ; brfalse next ; ret). Return gives back the same boolean.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo addOverride = AccessTools.Method(typeof(Picking), "AddOverridePicker");
            MethodInfo giveBack = AccessTools.Method(typeof(PerfToolListModule), "Return");
            if (addOverride == null || giveBack == null) throw new Exception("AddOverridePicker or Return not found");
            var list = new List<CodeInstruction>(instructions);
            CodeInstruction ldList = null;
            int nPool = 0, nOverride = 0, at = -1;
            for (int i = 0; i + 1 < list.Count; i++)
            {
                MethodInfo mi = list[i].operand as MethodInfo;
                if (mi == null || (list[i].opcode != OpCodes.Call && list[i].opcode != OpCodes.Callvirt)) continue;
                if (mi.Name == "ToPooledList")
                {
                    ldList = LdlocOf(list[i + 1]);
                    nPool++;
                }
                else if (mi == addOverride && EndsAfterTrue(list, i + 1))
                {
                    at = i + 1;
                    nOverride++;
                }
            }
            if (nPool != 1 || ldList == null) throw new Exception(nPool + " pool list(s) found, 1 expected");
            if (nOverride != 1) throw new Exception(nOverride + " AddOverridePicker call(s) followed by the end of the method, 1 expected");
            list.Insert(at, new CodeInstruction(OpCodes.Call, giveBack));
            list.Insert(at, ldList);
            return list;
        }

        // Returns the list to the pool when the forced tool was taken (the game method then ends without reading it).
        public static bool Return(bool taken, List<Picker> list)
        {
            if (taken && on && list != null)
            {
                try { CollectionPool.Dispose(list); }
                catch (Exception) { }
            }
            return taken;
        }
    }
}
