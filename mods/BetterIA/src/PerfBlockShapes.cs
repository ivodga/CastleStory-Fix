// Castle Story Fix - Better IA : block drawing objects destroyed on redraw (Performance)
//
// The placed blocks of a map chunk (megavoxel) are drawn by "Harvester" objects (one per material group), stored
// under /Jeu/MegaVoxels. At each redraw, the game (MaterialCombineDispatcher.ClearAll) empties these objects (meshes
// destroyed, display and collision off) and forgets their list, then creates new ones: the old ones are never
// destroyed and pile up for the whole game (675 after 4 minutes), in memory and in the scene hierarchy.
// Here: right before this cleanup, the objects of the list are also destroyed (end-of-frame destruction, after the
// game's cleanup). Nothing uses them anymore: neither the game nor Advanced Fog of War (its copy of the old look is
// made before, and it only keeps the objects of the new drawing, testing whether they still exist).
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Engine;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfBlockShapesModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<MaterialCombineDispatcher, List<MaterialCombineHarvester>> harvestersOf;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.formesblocs");
            try
            {
                harvestersOf = Fields.Getter<MaterialCombineDispatcher, List<MaterialCombineHarvester>>("_harvesters");
                harmony.Patch(Fields.Need(typeof(MaterialCombineDispatcher), "ClearAll", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfBlockShapesModule), "ClearPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Block drawing objects cleaned: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // The game then does its usual ClearAll on these same objects (still there until the end of the frame).
        static void ClearPrefix(MaterialCombineDispatcher __instance)
        {
            if (active == null || !active.Value || __instance == null) return;
            try
            {
                List<MaterialCombineHarvester> list = harvestersOf(__instance);
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    MaterialCombineHarvester h = list[i];
                    if (h != null) UnityEngine.Object.Destroy(h.gameObject);
                }
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogDebug("Block drawing objects cleaned: " + e.Message);
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
