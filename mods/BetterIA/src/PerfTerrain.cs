// Castle Story Fix - Better IA : terrain hits without redrawing blocks (Performance)
//
// Each hit on a terrain block that does not destroy it (pickaxe, projectile...) redraws the whole map chunk
// (16×16×16 megavoxel): all its voxels read again, then all the placed blocks it holds merged again (4 to 8 ms per
// megavoxel near a castle). Yet this redraw only draws placed blocks: the look of damaged terrain does not go through
// it (the damaged-terrain drawing there is empty, and the filled "surface" list is read by nobody). The result on
// screen is therefore the same.
// Here: the hit keeps its stone dust, without the redraw, when that redraw would change nothing on screen: chunk
// already drawn, no placed block whose damage level changed since (partial heal of a repair), no block straddling two
// chunks (tracking of PerfDamagedBlocks.cs, ChunkUpToDate). Otherwise, or if that tracking is not hooked, the game
// redraws as before. Terrain HP, its destruction (another path), the save and the network do not change. The block
// tracking of the Couches mod (postfix) is still called.
// A map chunk that does not exist yet is left to the game (it creates it as before).
using System;
using BepInEx.Configuration;
using Brix.Engine;
using Brix.External.Factories;
using Brix.Legacy;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfTerrainModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.terrain");
            try
            {
                harmony.Patch(Fields.Need(typeof(Architecte), "OnTerrainDamaged", new[] { typeof(XYZ), typeof(bool) }),
                    prefix: new HarmonyMethod(typeof(PerfTerrainModule), "DamagedPrefix") { priority = Priority.Low });
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Terrain hits without redraw: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // Postfixes (Couches) always run, even when this prefix skips the game method.
        static bool DamagedPrefix(XYZ position, bool withParticles, bool __runOriginal)
        {
            if (!__runOriginal) return false; // another prefix already skipped the method: nothing more
            if (active == null || !active.Value) return true;
            try
            {
                int g = Voxel.GetGScalaire(position.ToScalaire());
                if (Architecte.TryGetMegaVoxel(g) == null) return true;
                if (!PerfDamagedBlocksModule.ChunkUpToDate(g)) return true;
            }
            catch { return true; }
            if (withParticles)
                Particules.Emettre(EffetsParticules.StoneParticles, position.ToVector3(), Quaternion.identity, 3f);
            return false;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
