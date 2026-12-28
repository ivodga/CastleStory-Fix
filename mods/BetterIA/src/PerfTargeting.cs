// Castle Story Fix - Better IA: lighter shooter targeting (Performance)
//
// The game (AttackInfo.FindBestRangedTarget, every 10 frames for a shooter with no target, every 100 with a
// target) looks for "the closest shootable enemy" in 4 passes: characters at aggro/4, then aggro/2, then aggro,
// then crystals at aggro/2, stopping at the first pass that finds someone. Each pass
// (EnemyTracker.GetClosestEnemy) calls CanFireAt on EVERY enemy in the radius before comparing distances, and
// nearby enemies are tested again in each pass. CanFireAt simulates the arrow's trajectory (one Physics.Raycast per
// step, 30 to 80 per test).
//
// Here: same 4 passes, same calls, but in each pass the candidates are tested from nearest to farthest and
// the search stops at the first shootable one; a candidate already tested (not shootable) in a previous pass of the
// same call is not tested again. The real AttackInfo.CanFireAt method is called (so the version patched by other mods,
// e.g. the upright aiming of Archers.cs), never a copy.
//
// PROOF OF EQUIVALENCE (game code reread in the installed DLL, IL identical to the decompiled source):
//  1. One game pass = GetClosestEnemy(r, pred, layer):
//       pos = tracker.transform.position ; best = null ; num = +inf
//       foreach e in TrackingRegistry.GetCollisions(pos, r, layer, tracker.faction.EnemyFactions) (order O)
//         gc = e.gameComponent ; if IsAttackableEnemy(gc) && CanFireAt(gc.GameObject):
//           d = Vector3.Distance(gc.GameObject.transform.position, pos) ; if d < num (IL bge.un: false for NaN): best = gc
//     Result = among the attackable AND shootable candidates with distance d < +inf (not NaN), the one with the
//     smallest d, and on an exact tie of d the one that comes FIRST in order O (a tie later in O does not replace,
//     strict "<").
//  2. Here, same GetCollisions query (same arguments, reread at each pass like the game), same order O, same
//     IsAttackableEnemy filter, same distance. Candidates with d not < +inf are dropped (the game can never choose them).
//     They are put in a heap keyed by the total key (d, rank in O), then taken out in increasing order: the first
//     shootable one taken out has the smallest d among the shootable ones and, on a tie, the smallest rank in O. This
//     is exactly the result of point 1.
//  3. CanFireAt only depends on the world state (positions, physics, tools, ammo, stamina, vision) and does not
//     change it: nothing moves, nothing is registered in TrackingRegistry during the call. Its only writes are
//     working objects: AttackInfo.TargetCharacterLocation / TargetObjectLocation (always reset by Reset or
//     .Object = ... before any read, in CanFireAt and GetTemporaryLocationOf) and Profession.LocalAiming
//     (_target, _weapon, _powerMultiplier, _avoidAllies, testRay.origin: all rewritten by SetupFire before being read,
//     LocalAiming is read nowhere else; the real shot uses Locomotion.Aiming, another object, and does its
//     own CanFireAt). Therefore: (a) the order and number of CanFireAt calls change no result;
//     (b) a candidate tested not shootable in one pass is still not shootable in the next pass of the same call, it can
//     be dropped without testing again (a pass only ends with no result if all its candidates are not shootable,
//     so every candidate already tested is not shootable); (c) the state left after the call only differs in these
//     working objects, which nobody reads again.
//  4. The beginning (designated target: DestinationTarget != null && IsCloseEnemy && CanFireAt), the
//     MustAttackDestination case, GetAggroDistance(false), the radii ((float)aggro / 4f, / 2f, aggro, / 2f) and the
//     layers (Character = 1, Crystal = 32) are redone as is, in the same order.
//  Only possible difference: if the game itself threw an exception in CanFireAt on an enemy farther than
//  the target found (the game code guards against these cases), the game would abandon the search while here the
//  target is found. On an exception in this module, the original computation is run again.
//
// Unit AI only runs on the host; since the result is identical, nothing changes on the network.
// Setting off = the game's original method, identical.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Game.AI.Nodes;
using Brix.Game.Components;
using Brix.Game.Components.Tracking;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfTargetingModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;

        internal delegate bool CanFireD(AttackInfo self, GameObject enemy);
        static CanFireD canFireAt;

        // reused buffers (main thread only, no reentrancy): no allocation once at the right size
        static IGameComponent[] candGc = new IGameComponent[64];
        static float[] candD = new float[64];
        static int[] candRank = new int[64];
        static int[] heap = new int[64];
        static readonly HashSet<IGameComponent> tested = new HashSet<IGameComponent>(SameRef<IGameComponent>.Instance);
        static int errors;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.ciblage");
            try
            {
                canFireAt = Fields.Method<CanFireD>(typeof(AttackInfo), "CanFireAt", new[] { typeof(GameObject) });
                harmony.Patch(Fields.Need(typeof(AttackInfo), "FindBestRangedTarget", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfTargetingModule), "FindPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter shooter targeting: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        static bool FindPrefix(AttackInfo __instance)
        {
            if (active == null || !active.Value || canFireAt == null) return true;
            try
            {
                Find(__instance);
                return false;
            }
            catch (Exception e)
            {
                if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Lighter shooter targeting: error, game computation used (" + e + ")");
                return true; // the game redoes everything from the start (RangedTarget = null first)
            }
            finally
            {
                tested.Clear();
                Array.Clear(candGc, 0, candGc.Length); // keep no references to units
            }
        }

        // Same flow as AttackInfo.FindBestRangedTarget.
        static void Find(AttackInfo self)
        {
            self.RangedTarget = null;
            if (self.DestinationTarget != null && self.Attacker.IsCloseEnemy(self.DestinationTarget) && canFireAt(self, self.DestinationTarget))
            {
                self.RangedTarget = self.DestinationTarget;
                return;
            }
            if (self.AttackDestination == AttackInfo.AttackDestinationBehaviour.MustAttackDestination) return;
            int aggroDistance = self.Attacker.GetAggroDistance(false);
            tested.Clear();
            IGameComponent closest = Pass(self, (float)aggroDistance / 4f, TrackingLayer.Character);
            if (closest == null)
            {
                closest = Pass(self, (float)aggroDistance / 2f, TrackingLayer.Character);
                if (closest == null)
                {
                    closest = Pass(self, (float)aggroDistance, TrackingLayer.Character);
                    if (closest == null)
                    {
                        closest = Pass(self, (float)aggroDistance / 2f, TrackingLayer.Crystal);
                        if (closest == null) return;
                    }
                }
            }
            self.RangedTarget = closest.GameObject;
        }

        // Equivalent of Attacker.enemyTracker.GetClosestEnemy(maxRange, c => self.CanFireAt(c.GameObject), self, layers).
        static IGameComponent Pass(AttackInfo self, float maxRange, TrackingLayer layers)
        {
            EnemyTracker tracker = self.Attacker.enemyTracker;
            Vector3 position = tracker.transform.position;
            int n = 0, rank = 0;
            foreach (TrackingRegistry.TrackingEntry entry in TrackingRegistry.GetCollisions(position, maxRange, layers, tracker.faction.EnemyFactions))
            {
                IGameComponent gc = entry.gameComponent;
                int r = rank++;
                if (!tracker.IsAttackableEnemy(gc)) continue;
                if (tested.Contains(gc)) continue; // already tested not shootable in a previous pass (proof 3b)
                GameObject go = gc.GameObject;
                if (go == null) continue; // destroyed: CanFireAt (IsNullOrReleased) refuses it in the game; avoids an exception on .transform
                float d = Vector3.Distance(go.transform.position, position);
                if (!(d < float.PositiveInfinity)) continue; // NaN or +inf: never chosen by the game
                if (n == candGc.Length) Grow();
                candGc[n] = gc; candD[n] = d; candRank[n] = r; heap[n] = n;
                n++;
            }
            if (n == 0) return null;

            // min-heap on (distance, rank in the query order)
            for (int i = n / 2 - 1; i >= 0; i--) SiftDown(i, n);
            int size = n;
            while (size > 0)
            {
                int c = heap[0];
                size--;
                heap[0] = heap[size];
                if (size > 0) SiftDown(0, size);
                IGameComponent gc = candGc[c];
                if (canFireAt(self, gc.GameObject)) return gc;
                tested.Add(gc);
            }
            return null;
        }

        static bool Less(int a, int b)
        {
            float da = candD[a], db = candD[b];
            return da < db || (da == db && candRank[a] < candRank[b]);
        }

        static void SiftDown(int i, int size)
        {
            int x = heap[i];
            while (true)
            {
                int l = 2 * i + 1;
                if (l >= size) break;
                int m = l;
                if (l + 1 < size && Less(heap[l + 1], heap[l])) m = l + 1;
                if (!Less(heap[m], x)) break;
                heap[i] = heap[m];
                i = m;
            }
            heap[i] = x;
        }

        static void Grow()
        {
            int len = candGc.Length * 2;
            Array.Resize(ref candGc, len);
            Array.Resize(ref candD, len);
            Array.Resize(ref candRank, len);
            Array.Resize(ref heap, len);
        }
    }
}
