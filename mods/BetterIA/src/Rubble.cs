// Castle Story Fix - Better IA : no rubble from explosions
//
// Blocks destroyed by an explosion (barrels, alchemist bombs, catapult boulders… anything going through the game's
// generic explosion, ExplosionGameplay) no longer leave physical rubble: the block disappears with its dust cloud,
// without debris that flies, stays hanging and slows the game down. Other destructions (digging, rams and siege
// engines, collapsing blocks) keep their rubble.
using System;
using Brix.Engine;
using Brix.Game.Components;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class RubbleModule : MonoBehaviour
    {
        static bool inExplosion;
        static Harmony harmony;

        void Awake()
        {
            harmony = new Harmony("castlestoryfix.betteria.gravats");
            try
            {
                harmony.Patch(AccessTools.Method(typeof(ExplosionGameplay), "ApplyTerrainDammage"),
                    prefix: new HarmonyMethod(typeof(RubbleModule), "TerrainPrefix"),
                    finalizer: new HarmonyMethod(typeof(RubbleModule), "TerrainFinalizer"));
                harmony.Patch(AccessTools.Method(typeof(Architecte), "ProcessVoxelDestruction"),
                    prefix: new HarmonyMethod(typeof(RubbleModule), "DestructionPrefix"));
            }
            catch (Exception e)
            {
                inExplosion = false;
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Explosion rubble: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            inExplosion = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        static void TerrainPrefix() { inExplosion = true; }

        static Exception TerrainFinalizer(Exception __exception)
        {
            inExplosion = false;
            return __exception;
        }

        // block destroyed during an explosion's damage: dust kept, no rubble
        static void DestructionPrefix(ref bool withGarnotte)
        {
            if (inExplosion) withGarnotte = false;
        }
    }
}
