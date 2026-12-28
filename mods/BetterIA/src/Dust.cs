// Castle Story Fix - Better IA : capped stone dust
//
// For each damaged placed block, the game creates a new dust effect (an object with its particle system), destroyed
// 3 s later. An explosion that damages 250 blocks creates 250 in the same frame: measured, 85 % of the time of an
// explosion's damage to blocks (41 ms out of 47 for 105 blocks), then 250 effects to display for 3 s.
// Here: at most N dust clouds per frame; the extra blocks are damaged the same, without dust.
// Damage, block destruction and the network do not change (each player caps their own display).
using System;
using BepInEx.Configuration;
using Brix.Engine;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class DustModule : MonoBehaviour
    {
        // stone dust clouds at most per frame (old setting « Poussières de pierre par image », 1.38.0)
        const int PerFrame = 8;
        static int frame = -1, shown;
        Harmony harmony;

        void Awake()
        {
            harmony = new Harmony("castlestoryfix.betteria.poussieres");
            try
            {
                var target = AccessTools.Method(typeof(Architecte), "OnPlacedBlockDamaged");
                if (target == null) throw new Exception("Architecte.OnPlacedBlockDamaged not found");
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(DustModule), "DamagedPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Stone dust: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        static void DamagedPrefix(ref bool withParticles)
        {
            if (!withParticles) return;
            int f = Time.frameCount;
            if (f != frame) { frame = f; shown = 0; }
            if (shown >= PerFrame) withParticles = false;
            else shown++;
        }
    }
}
