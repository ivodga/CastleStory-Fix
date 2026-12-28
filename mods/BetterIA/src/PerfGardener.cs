// Castle Story Fix - Better IA : vegetation detail recomputed at the same rate whatever the frame rate (Performance)
//
// Every frame, the terrain "gardener" (Jardinier.Travailler, called by TerrainLoop.Update) recomputes the level of
// detail of the trees and plants of 100 map chunks (MegaVoxel.CalculateNatureLod), in turn. The game was tuned for 60
// frames per second: 6,000 chunks per second. At 144 frames per second it does 14,400 per second, without a more
// accurate picture (detail only changes with the distance to the camera).
// Here: the frame's chunk count follows the real elapsed time (Time.unscaledDeltaTime × 6,000 per second, fractions
// carried to the next frame), at least 1, at most the game's count (100, or fewer if there are fewer chunks). At 60
// frames per second or less: exactly like the game. Above: each chunk is revisited as often as at 60 frames per second,
// in the same order.
// After the call, the game's count is restored (Jardinier.WorkPerFrame = min(chunk count, 100), as the game computes it
// itself at each addition or removal).
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Engine;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfGardenerModule : MonoBehaviour
    {
        const float PerSecond = 6000f; // game rate at 60 frames per second (100 per frame)
        const int GameMax = 100;       // Jardinier.MaxWorkPerFrame

        static ConfigEntry<bool> active;
        static Func<Jardinier, List<MegaVoxel>> listOf;
        static float remainder;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.jardinier");
            try
            {
                listOf = Fields.Getter<Jardinier, List<MegaVoxel>>("listeMV");
                harmony.Patch(Fields.Need(typeof(Jardinier), "Travailler", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfGardenerModule), "WorkPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfGardenerModule), "WorkFinalizer"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Vegetation detail at a fixed rate: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void WorkPrefix(Jardinier __instance, out bool __state)
        {
            __state = false;
            if (active == null || !active.Value) return;
            int max = __instance.WorkPerFrame;
            if (max <= 1) return;
            float budget = remainder + Time.unscaledDeltaTime * PerSecond;
            int n = (int)budget;
            if (n < 1) n = 1;
            if (n >= max) { n = max; remainder = 0f; }       // slow frame: like the game, nothing carried over
            else remainder = Mathf.Max(0f, budget - n);
            if (n == max) return;
            __instance.WorkPerFrame = n;
            __state = true;
        }

        static Exception WorkFinalizer(Jardinier __instance, bool __state, Exception __exception)
        {
            if (__state)
            {
                try { __instance.WorkPerFrame = Mathf.Min(listOf(__instance).Count, GameMax); } catch { }
            }
            return __exception;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
