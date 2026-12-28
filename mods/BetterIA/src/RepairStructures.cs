// Castle Story Fix - Better IA : the Repair task also repairs damaged structures
//
// The game's Repair task (RepairProject) only creates a repair (RepairGoal) for the damaged BLOCKS of its zone:
// RepairGoalProvider.VoxelNeedsGoal only looks at the block data of each cell (BlockEngine). Structures (doors,
// catapults, workshops, racks…: objects with an ObjectDamageReceiver) have no block data: they never got a repair,
// even when marked in the zone. In the game they healed by themselves; the Ram mod reduces that healing ("workers must
// repair"), hence structures that stay damaged.
// Here: for a cell without a damaged block, if a structure of the site's faction occupies the cell and is damaged, a
// repair is requested, a single one per structure (on the first cell it occupies). The game's repair already knows how
// to heal a structure: its damage receiver (AdaptativeDamageReceiver) takes the one of the volume occupying its cell;
// each hit heals by the worker's repair strength, and the task ends when the structure is no longer damaged (the
// repair then disappears at the next update of the zone, every 15 s at most).
// Excluded: blueprints (not built yet), crystals (they keep their own regeneration), structures of another faction.
// Always on (former setting « Réparer les structures »).
using System;
using BepInEx.Configuration;
using Brix.Engine;
using Brix.External.Factories;
using Brix.Game.AI;
using Brix.Game.AI.Damage;
using Brix.Game.Components;
using Brix.Game.Components.Volumes;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class RepairStructuresModule : MonoBehaviour
    {
        static int given; static float nextLog;

        void Awake()
        {
            // fix always on (former setting « Réparer les structures », 1.38.0)
            try
            {
                var h = new Harmony("castlestoryfix.betteria.reparerstructures");
                h.Patch(AccessTools.Method(typeof(RepairGoalProvider), "VoxelNeedsGoal"), postfix: new HarmonyMethod(typeof(RepairStructuresModule), "NeedsPostfix"));
                BetterIAPlugin.Log.LogInfo("Repair structures: hooked");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Repair structures: not hooked, the game only repairs blocks (" + e.Message + ")"); }
        }

        static void NeedsPostfix(RepairGoalProvider __instance, XYZ pos, ref SpawnOrder __result)
        {
            try
            {
                if (!object.ReferenceEquals(__result.key, null)) return; // damaged block: game repair
                foreach (IVolume v in VolumeRegistry.VolumesWithPropertyAt(pos, VProperty.occupy))
                {
                    if (v == null || !Damaged(v, __instance)) continue;
                    if (FirstCell(v) != pos) continue; // a single repair per structure
                    __result = new SpawnOrder(pos, XYZ.zero, Test.RepairGoal);
                    given++;
                    if (Time.realtimeSinceStartup >= nextLog)
                    {
                        nextLog = Time.realtimeSinceStartup + 30f;
                        BetterIAPlugin.Log.LogInfo("Repair structures: " + v.Name + " damaged (" + Mathf.RoundToInt(v.DamageReceiver.CurrentHP) + " / " + Mathf.RoundToInt(v.DamageReceiver.MaxHP) + " HP): repair requested at " + pos + " (" + given + " request(s) since launch)");
                    }
                    return;
                }
            }
            catch (Exception e) { Errors(e); }
        }

        static bool Damaged(IVolume v, RepairGoalProvider provider)
        {
            var dr = v.DamageReceiver as ObjectDamageReceiver;
            if (dr == null || !dr.IsDamaged) return false;
            GameObject go = v.GameObject;
            if (go == null || go.GetComponent<Blueprint>() != null || go.GetComponent<FireflyNest>() != null) return false;
            Project p = provider.GetComponent<Project>();
            return p != null && v.Faction != null && v.Faction == p.faction;
        }

        // first occupied cell of the structure, in its volume order (always the same)
        static XYZ FirstCell(IVolume v)
        {
            foreach (var kv in v)
                if ((kv.Value & VPropertyMask.occupy) != 0) return kv.Key;
            return v.Position;
        }

        static int errors;
        static void Errors(Exception e) { if (errors++ < 5) BetterIAPlugin.Log.LogWarning("Repair structures: " + e.Message); }
    }
}
