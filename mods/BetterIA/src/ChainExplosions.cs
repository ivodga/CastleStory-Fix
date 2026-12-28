// Castle Story Fix - Better IA : spread chain explosions
//
// In the game, an object that explodes on death (ExplodeOnDeath: explosive barrel...) spawns its explosion right away.
// A pile of barrels therefore destroys dozens of objects and spawns dozens of explosions over two or three frames: the
// game freezes (measured: more than 120 ms per frame for 2 explosions and 33 barrels).
// Here, a single chain explosion goes off per frame: the next ones wait their turn, in order, where their object was
// destroyed, at most a few frames later. The object disappears at the same moment as in the game; damage, radius, side
// and effect of the explosion are the game's. Host only (where the game spawns explosions); the other players receive
// them as usual.
using System;
using System.Collections.Generic;
using Brix.Engine;
using Brix.Game;
using Brix.Game.Components;
using Brix.Lifecycle.Pooling;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class ChainExplosionsModule : MonoBehaviour
    {
        struct Pending
        {
            public Faction Faction;
            public Vector3 Pos;
            public float Intensity;
            public string Effect;
        }

        const int PerFrame = 1;      // chain explosions going off per frame
        const int MaxQueued = 500;   // beyond that (extreme case), they go off as in the game

        static readonly Queue<Pending> queue = new Queue<Pending>();
        static int frame = -1, spawnedThisFrame;
        static bool draining;
        static int delayedTotal;
        static Harmony harmony;

        void Awake()
        {
            try
            {
                harmony = new Harmony("castlestoryfix.betteria.chainexplosions");
                harmony.Patch(AccessTools.Method(typeof(ExplodeOnDeath), "Explode"), prefix: new HarmonyMethod(typeof(ChainExplosionsModule), "ExplodePrefix"));
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Chain explosions: not hooked, game behaviour (" + e.Message + ")"); }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            queue.Clear();
        }

        static void CountFrame()
        {
            if (Time.frameCount != frame) { frame = Time.frameCount; spawnedThisFrame = 0; }
        }

        static bool ExplodePrefix(ExplodeOnDeath __instance)
        {
            try
            {
                if (draining || __instance == null || !UnityEngine.Networking.NetworkServer.active) return true;
                CountFrame();
                if (spawnedThisFrame < PerFrame && queue.Count == 0) { spawnedThisFrame++; return true; }
                if (queue.Count >= MaxQueued) return true;
                GameObject go = ((Component)__instance).gameObject;
                queue.Enqueue(new Pending
                {
                    Faction = Faction.GetFaction(go),
                    Pos = ((Component)__instance).transform.position,
                    Intensity = __instance.intensity,
                    Effect = __instance.DoDamage ? "Explosion" : "Safe"
                });
                delayedTotal++;
                // what the end of the game's Explode does: the destroyed object disappears now
                ObjectPoolSingleton.Release(go);
                return false;
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Chain explosions: " + e.Message);
                return true;
            }
        }

        void Update()
        {
            if (queue.Count == 0) return;
            if (!Brix.Audio.SoundEngine.GameIsReady)
            {
                queue.Clear(); // game left
                return;
            }
            CountFrame();
            draining = true;
            try
            {
                while (queue.Count > 0 && spawnedThisFrame < PerFrame)
                {
                    Pending p = queue.Dequeue();
                    spawnedThisFrame++;
                    try { Architecte.ExplosionSimple(p.Faction, p.Pos, p.Intensity, p.Effect); }
                    catch (Exception e) { BetterIAPlugin.Log.LogWarning("Chain explosions: explosion lost (" + e.Message + ")"); }
                }
            }
            finally { draining = false; }
            if (queue.Count == 0 && delayedTotal > 0)
            {
                BetterIAPlugin.Log.LogInfo("Chain explosions: " + delayedTotal + " explosion(s) spread over the next frames");
                delayedTotal = 0;
            }
        }
    }
}
