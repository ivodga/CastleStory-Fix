// Castle Story Fix - Better IA: damaged blocks redrawn only when their look changes (Performance)
//
// Every time a placed block loses health, the game redraws its whole map chunk (megavoxel): re-merging
// all the placed blocks it contains, 4 to 8 ms. Yet a damaged block only has 5 looks: intact, then 4 damage
// stages (up to 25 %, 50 %, 75 %, more; DefaultVoxelDisplayDataGenerator). A block that takes 20 arrows only
// changes its look 4 times at most.
// Here: the stage actually drawn for each block is remembered, at the moment its map chunk (the one of its root
// cell, the only one the game redraws after a hit) draws it (RootBlockData.RedrawVoxel, during
// MegaVoxel.AfficherSpecial). A hit only loses its redraw if that redraw would change nothing on screen:
//  - the hit block stays at the drawn stage;
//  - no other block of the same chunk changed stage since the last draw (partial heal from a repair,
//    which the game does not redraw right away: tracked through RootBlockData.Damage);
//  - the chunk contains no block straddling two chunks (drawn by each of them; the game only redraws
//    the root cell's one, the other copy refreshes at the next redraw);
//  - the chunk has already been drawn since entering the game.
// In every other case, the game redraws as before. The stone dust is kept (only once).
// With the Incendies (fires) mod: it already skips this redraw for burning blocks whose burn level does not change;
// this prefix runs after it and after the per-frame stone dust (Dust.cs, which may remove the dust): it does
// nothing if another prefix already skipped the game method (no extra dust).
// The same tracking serves "Terrain hits without redraw" (PerfTerrain.cs, ChunkUpToDate).
// The display is each player's own: nothing changes in damage, destruction or the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Engine;
using Brix.External.Factories;
using Brix.Legacy;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfDamagedBlocksModule : MonoBehaviour
    {
        const int NoMegaVoxel = int.MinValue;
        static ConfigEntry<bool> active;
        static bool tracking;                                      // draw tracking hooked (also used by PerfTerrain)
        static int drawingMv = NoMegaVoxel;                        // megavoxel being drawn (AfficherSpecial)
        static readonly Dictionary<XYZ, int> drawn = new Dictionary<XYZ, int>(); // root cell -> drawn stage
        static readonly HashSet<int> drawnMv = new HashSet<int>();  // chunks drawn at least once
        static readonly HashSet<int> staleMv = new HashSet<int>();  // a block changed stage there without redraw
        static readonly HashSet<int> crossMv = new HashSet<int>();  // contains a block straddling two chunks
        static readonly HashSet<XYZ> crossRoots = new HashSet<XYZ>(); // root cells of straddling blocks
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.blocsabimes");
            try
            {
                harmony.Patch(Fields.Need(typeof(MegaVoxel), "AfficherSpecial", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "DrawPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "DrawFinalizer"));
                harmony.Patch(Fields.Need(typeof(RootBlockData), "RedrawVoxel", new[] { typeof(MaterialCombineDispatcher) }),
                    postfix: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "RedrawPostfix"));
                harmony.Patch(Fields.Need(typeof(RootBlockData), "set_Damage", new[] { typeof(float) }),
                    postfix: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "DamageSetPostfix"));
                harmony.Patch(Fields.Need(typeof(Architecte), "ClearMegaVoxels", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "ClearPostfix"));
                tracking = true;
                // last: the skip is only active if the drawn-stage tracking is in place
                harmony.Patch(Fields.Need(typeof(Architecte), "OnPlacedBlockDamaged", new[] { typeof(BlockData), typeof(bool) }),
                    prefix: new HarmonyMethod(typeof(PerfDamagedBlocksModule), "DamagedPrefix") { priority = Priority.Low });
            }
            catch (Exception e)
            {
                tracking = false;
                try { harmony.UnpatchSelf(); } catch { }
                ClearAll();
                BetterIAPlugin.Log.LogWarning("Damaged blocks redrawn when their look changes: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // Same thresholds as DefaultVoxelDisplayDataGenerator.ResolveDamageMaterial; 0 = intact look (IsDamaged false).
        static int StageOf(float damage)
        {
            if (!(damage > 0f)) return 0;
            return damage > 0.75f ? 4 : damage > 0.5f ? 3 : damage > 0.25f ? 2 : 1;
        }

        static void ClearAll()
        {
            drawn.Clear(); drawnMv.Clear(); staleMv.Clear(); crossMv.Clear(); crossRoots.Clear();
            drawingMv = NoMegaVoxel;
        }

        // Map chunk whose redraw would change nothing on screen (apart from the hit block, checked separately).
        internal static bool ChunkUpToDate(int g)
        {
            return tracking && drawnMv.Contains(g) && !staleMv.Contains(g) && !crossMv.Contains(g);
        }

        static void DrawPrefix(MegaVoxel __instance, out int __state)
        {
            __state = NoMegaVoxel;
            if (__instance == null) { drawingMv = NoMegaVoxel; return; }
            int g = __instance.gScalaire;
            __state = g;
            drawingMv = g;
            // the whole chunk is redrawn with the current state: it is up to date again
            drawnMv.Add(g);
            staleMv.Remove(g);
            crossMv.Remove(g);
        }

        static Exception DrawFinalizer(Exception __exception, int __state)
        {
            drawingMv = NoMegaVoxel;
            if (__exception != null && __state != NoMegaVoxel) staleMv.Add(__state); // drawing interrupted: not sure
            return __exception;
        }

        // Always kept up to date, even with the setting off: when turned back on, the tracking is right.
        static void RedrawPostfix(RootBlockData __instance)
        {
            if (drawingMv == NoMegaVoxel || __instance == null) return;
            try
            {
                XYZ p = __instance.Position;
                int rootMv = Voxel.GetGScalaire(p.ToScalaire());
                if (rootMv == drawingMv)
                {
                    drawn[p] = StageOf(__instance.Damage);
                    if (crossRoots.Contains(p)) crossMv.Add(drawingMv);
                }
                else
                {
                    // copy of a straddling block: neither this chunk nor its root cell's skip a redraw
                    crossRoots.Add(p);
                    crossMv.Add(drawingMv);
                    crossMv.Add(rootMv);
                }
            }
            catch { if (drawingMv != NoMegaVoxel) staleMv.Add(drawingMv); }
        }

        // Health changed (hit, partial heal...): if the stage is no longer the drawn one, the chunk is no longer up to date.
        static void DamageSetPostfix(RootBlockData __instance)
        {
            if (__instance == null) return;
            try
            {
                XYZ p = __instance.Position;
                int was;
                if (!drawn.TryGetValue(p, out was) || StageOf(__instance.Damage) != was)
                    staleMv.Add(Voxel.GetGScalaire(p.ToScalaire()));
            }
            catch { }
        }

        static void ClearPostfix()
        {
            ClearAll();
        }

        static bool DamagedPrefix(BlockData bd, bool withParticles, bool __runOriginal)
        {
            if (!__runOriginal) return false; // already skipped by another prefix (Incendies): nothing more
            if (active == null || !active.Value || bd == null) return true;
            try
            {
                RootBlockData root = bd.RootOrSelf;
                if (root == null) return true;
                XYZ p = root.Position;
                if (!ChunkUpToDate(Voxel.GetGScalaire(p.ToScalaire()))) return true;
                int was;
                if (!drawn.TryGetValue(p, out was) || StageOf(root.Damage) != was) return true;
            }
            catch { return true; }
            if (withParticles)
                Particules.Emettre(EffetsParticules.StoneParticles, bd.OffsetedPosition, Quaternion.identity, 3f);
            return false;
        }

        void OnDestroy()
        {
            tracking = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            ClearAll();
        }
    }
}
