// Castle Story Fix - Extra unloads (part of the Better IA mod)
//
// Resources.UnloadUnusedAssets walks every loaded object and the game memory: ~0.3 s in the menu, 0.7 to 0.9 s once a
// game is loaded (game log: "Unloading 0 unused Assets ... Total: 778 ms"). Unity already does it at each scene change
// (menu -> game, game -> menu). Two calls of the game redo it right after, for nothing (0 objects freed in the log):
//  - I2 Localization (ResourceManager.CleanResourceCache): at each update of the translated texts (in the menu, while
//    loading, when going back to the menu); only its small name cache is worth emptying;
//  - Architecte.OnDestroy (leaving a game): the next scene (menu) redoes this unload.
// Each fix is independent: if it cannot be set, the game keeps its original behaviour.
// Nothing visible changes: unused objects are freed at the next scene change.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class UnloadingModule : MonoBehaviour
    {
        Harmony harmony;
        static FieldInfo cacheField, scheduledField;
        static int i2Skipped, archSkipped;

        void Awake()
        {
            harmony = new Harmony("castlestoryfix.betteria.dechargements");
            int ok = 0;
            // 1. I2: empty the name cache without a full unload
            try
            {
                Type rm = typeof(I2.Loc.ResourceManager);
                cacheField = AccessTools.Field(rm, "mResourcesCache");
                scheduledField = AccessTools.Field(rm, "mCleaningScheduled");
                MethodInfo m = AccessTools.Method(rm, "CleanResourceCache");
                if (m == null || cacheField == null || scheduledField == null) throw new Exception("method or field not found");
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(UnloadingModule), "CleanPrefix"));
                ok++;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Extra unloads: translations not changed (" + e.Message + ")"); }
            // 2. Architecte.OnDestroy: the call to Resources.UnloadUnusedAssets is removed (the rest is kept)
            try
            {
                MethodInfo m = AccessTools.Method(typeof(Brix.Engine.Architecte), "OnDestroy");
                if (m == null) throw new Exception("method not found");
                harmony.Patch(m, transpiler: new HarmonyMethod(typeof(UnloadingModule), "ArchTranspiler"));
                ok++;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Extra unloads: leaving a game not changed (" + e.Message + ")"); }
            BetterIAPlugin.Log.LogInfo("Extra unloads: " + ok + "/2 fix(es) set");
        }

        // Same work as the original, without Resources.UnloadUnusedAssets. If anything goes wrong: the original.
        static bool CleanPrefix(I2.Loc.ResourceManager __instance)
        {
            try
            {
                var cache = cacheField.GetValue(__instance) as System.Collections.IDictionary;
                if (cache == null) return true;
                cache.Clear();
                __instance.CancelInvoke();
                scheduledField.SetValue(__instance, false);
                if (++i2Skipped == 1 || i2Skipped % 20 == 0)
                    BetterIAPlugin.Log.LogInfo("Extra unloads: " + i2Skipped + " full unload(s) of translations avoided");
                return false;
            }
            catch { return true; }
        }

        static IEnumerable<CodeInstruction> ArchTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo unload = AccessTools.Method(typeof(Resources), "UnloadUnusedAssets");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                // "Resources.UnloadUnusedAssets();": call + pop -> ldnull + pop (same stack, nothing called)
                if (unload != null && list[i].opcode == OpCodes.Call && Equals(list[i].operand, unload)
                    && i + 1 < list.Count && list[i + 1].opcode == OpCodes.Pop)
                {
                    var ld = new CodeInstruction(OpCodes.Ldnull);
                    ld.labels.AddRange(list[i].labels);
                    ld.blocks.AddRange(list[i].blocks);
                    list[i] = ld;
                    n++;
                }
            }
            archSkipped = n;
            if (n != 1) BetterIAPlugin.Log.LogWarning("Extra unloads: leaving a game, " + n + " call(s) removed (1 expected)");
            return list;
        }

        void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchSelf();
        }
    }
}
