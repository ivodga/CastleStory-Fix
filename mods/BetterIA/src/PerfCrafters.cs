// Castle Story Fix - Better IA : workshop AI trees built once (Performance)
//
// Measured (Debug Tools AI probe, invasion): the two AI steps that create the most memory are "CurrentWork" (98 MB per
// minute) and "PendingWork" (96 MB per minute). They are the workshops' (CraftingLabor.Initialize): each is a dynamic
// step that calls ProcessCurrentWorkSequence() / ProcessPendingWorkSequence() again and rebuilds its whole tree
// (selector, conditions, actions, labels) at each pass of the loop. Workers (Labor.Initialize) use the SAME functions
// of BaseLabor, but build the tree only once ("CurrentWork Sequence", almost nothing in memory). Here: workshops do
// like workers. The three workshop steps (CurrentWork, Queue, PendingWork) are replaced, right after
// CraftingLabor.Initialize, by their tree built once; same names, same delays (1, 10, 1 tick), same logic.
// Host and players: the AI only runs on the host.
using System;
using System.Reflection;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Game.Components;
using HarmonyLib;
using Motus.Behavior;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfCraftersModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;
        static MethodInfo addOrSet, current, pending, queue;
        static int done, failed;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.artisans");
            try
            {
                addOrSet = AccessTools.Method(typeof(MultiBehavior), "AddOrSetSequence", new[] { typeof(Node), typeof(int), typeof(string) });
                current = AccessTools.Method(typeof(BaseLabor), "ProcessCurrentWorkSequence");
                pending = AccessTools.Method(typeof(BaseLabor), "ProcessPendingWorkSequence");
                queue = AccessTools.Method(typeof(CraftingLabor), "ProcessQueue");
                if (addOrSet == null || current == null || pending == null || queue == null) throw new Exception("method not found");
                harmony.Patch(AccessTools.Method(typeof(CraftingLabor), "Initialize"), postfix: new HarmonyMethod(typeof(PerfCraftersModule), "Post"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Workshops without rebuilt tree: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void Post(CraftingLabor __instance)
        {
            if (active == null || !active.Value || __instance == null) return;
            try
            {
                // same calls as CraftingLabor.Initialize, without the dynamic step that rebuilds the tree
                addOrSet.Invoke(__instance, new object[] { (Node)current.Invoke(__instance, null), 1, "CurrentWork" });
                addOrSet.Invoke(__instance, new object[] { (Node)queue.Invoke(__instance, null), 10, "Queue" });
                addOrSet.Invoke(__instance, new object[] { (Node)pending.Invoke(__instance, null), 1, "PendingWork" });
                if (done++ == 0) BetterIAPlugin.Log.LogInfo("Workshops without rebuilt tree: tree built once (first workshop: " + __instance.name + ")");
            }
            catch (Exception e)
            {
                if (failed++ < 3) BetterIAPlugin.Log.LogWarning("Workshops without rebuilt tree: " + __instance.name + " keeps the game tree (" + e.GetBaseException().Message + ")");
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
