// Castle Story Fix - Archers (BepInEx 5 + Harmony, .NET 3.5)
//
// Replaces the old byte patches v0.1, v0.3 and v0.6, now adjustable live:
//  1. Arrow start point (Archery.ProjectileFire): the arrow leaves from the point
//     validated by the shot test (aim point) instead of the hand.
//  2. Hold position (ArcherActor.ToUnit / ToGameComponent): a click on an enemy
//     gives the "hold position and attack with priority" order instead of "go attack".
//     Applies to every Archer-type unit (bow, crossbow, sling, alchemist, geomancer).
//  3. Upright aiming (ProjectileAiming.GetProjectileAimingPosition): the shot test keeps
//     the archer upright and facing the target, instead of tilting him toward a target below.
// Each fix turned off = original game behaviour, identical.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Brix.Game.AI;
using Brix.Game.AI.InstructionType;
using Brix.Game.Locomotion;
using Brix.Utils.Locomotion;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class ArchersModule : MonoBehaviour
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> HoldPositionOnAttack, HoldPositionOnObjects;
        // fixes always on (former settings "Tir depuis le point de visée" and "Viser debout")
        internal const bool ArrowFromAimPoint = true, UprightAiming = true;

        static MethodInfo miStart, miAim;
        static FieldInfo fiParent; // ProjectileAiming is not a component: its "transform" is the private field _parent
        static FieldInfo fiGoAttack, fiHold;

        void Awake()
        {
            Log = BetterIAPlugin.Log;
            CfgRename.Drop(BetterIAPlugin.Cfg, "Archers", "Tir depuis le point de visée", "Flèche depuis le point de visée", "Viser debout", "Visée debout");
            HoldPositionOnAttack = BetterIAPlugin.Cfg.Bind(ModSettings.Archers, "Shoot without moving", true,
                new ConfigDescription("The archer shoots from where he stands instead of moving in.", null, 50));
            // also on buildings and objects (former separate setting, on; 1.38.0)
            HoldPositionOnObjects = HoldPositionOnAttack;

            try
            {
                miStart = AccessTools.PropertyGetter(typeof(Archery), "ProjectileStartingPosition");
                miAim = AccessTools.PropertyGetter(typeof(Archery), "ProjectileAimingPosition");
                fiParent = AccessTools.Field(typeof(ProjectileAiming), "_parent");
                fiGoAttack = AccessTools.Field(typeof(Order.Combat), "GoAttackDirectly");
                fiHold = AccessTools.Field(typeof(Order.Combat), "HoldPositionAndAttackWithPriority");
                if (miStart == null || miAim == null || fiParent == null || fiGoAttack == null || fiHold == null)
                    throw new Exception("game member not found");

                var h = new Harmony("castlestoryfix.archers");
                h.Patch(AccessTools.Method(typeof(Archery), "ProjectileFire"),
                    transpiler: new HarmonyMethod(typeof(ArchersModule), "FireTranspiler")); 
                var actor = AccessTools.TypeByName("Brix.Input.ContextualOrders.ArcherActor");
                if (actor == null) throw new Exception("ArcherActor not found");
                h.Patch(AccessTools.Method(actor, "ToUnit"), transpiler: new HarmonyMethod(typeof(ArchersModule), "OrderTranspilerUnit"));
                h.Patch(AccessTools.Method(actor, "ToGameComponent"), transpiler: new HarmonyMethod(typeof(ArchersModule), "OrderTranspilerObject"));
                h.Patch(AccessTools.Method(typeof(ProjectileAiming), "GetProjectileAimingPosition"),
                    prefix: new HarmonyMethod(typeof(ArchersModule), "AimingPrefix"));
                Log.LogInfo("Archer fixes active (adjustable in the Mods menu)");
            }
            catch (Exception e)
            {
                Log.LogError("Archers: initialization failed, original behaviour.\n" + e);
            }
        }

        // ----- 1. Arrow start point -----

        static IEnumerable<CodeInstruction> FireTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            bool done = false;
            foreach (CodeInstruction ci in instructions)
            {
                if (!done && ci.Calls(miStart))
                {
                    // Stack: [Archery] -> Vector3. Our static method takes the Archery and returns the Vector3.
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ArchersModule), "ArrowStart")) { labels = ci.labels, blocks = ci.blocks };
                    done = true;
                    continue;
                }
                yield return ci;
            }
            if (!done) Log.LogWarning("Archers: arrow start point not found in ProjectileFire, fix 1 inactive");
        }

        static Vector3 ArrowStart(Archery archery)
        {
            return ArrowFromAimPoint ? archery.ProjectileAimingPosition : archery.ProjectileStartingPosition;
        }

        // ----- 2. Hold position -----

        static IEnumerable<CodeInstruction> OrderTranspilerUnit(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAttackOrder(instructions, "AttackOrderUnit");
        }

        static IEnumerable<CodeInstruction> OrderTranspilerObject(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAttackOrder(instructions, "AttackOrderObject");
        }

        static IEnumerable<CodeInstruction> ReplaceAttackOrder(IEnumerable<CodeInstruction> instructions, string helper)
        {
            int n = 0;
            var result = new List<CodeInstruction>();
            foreach (CodeInstruction ci in instructions)
            {
                if (ci.LoadsField(fiGoAttack))
                {
                    result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ArchersModule), helper)) { labels = ci.labels, blocks = ci.blocks });
                    n++;
                    continue;
                }
                result.Add(ci);
            }
            if (n == 0) Log.LogWarning("Archers: attack order not found (" + helper + "), fix inactive for this case");
            return result;
        }

        // Click on an enemy unit.
        static CombatInstruction<GameObject> AttackOrderUnit()
        {
            return HoldPositionOnAttack.Value ? Order.Combat.HoldPositionAndAttackWithPriority : Order.Combat.GoAttackDirectly;
        }

        // Click on an enemy building or object.
        static CombatInstruction<GameObject> AttackOrderObject()
        {
            return HoldPositionOnAttack.Value && HoldPositionOnObjects.Value ? Order.Combat.HoldPositionAndAttackWithPriority : Order.Combat.GoAttackDirectly;
        }

        static int aimErrors;

        // ----- 3. Upright aiming -----
        // Same computation as the game, except the direction: flattened to horizontal (the archer stays upright).
        static bool AimingPrefix(ProjectileAiming __instance, Vector3 projectileAimingPosition, Vector3 positionAdjustment, ref Vector3 __result)
        {
            if (!UprightAiming) return true; // original computation
            try
            {
                var t = (Transform)fiParent.GetValue(__instance);
                Location target = __instance.Target;
                if (t == null || target == null) return true;
                Vector3 pos = t.position;
                Vector3 dir = (target.Position - positionAdjustment - pos).Flatten();
                if (dir.sqrMagnitude < 1e-6f) return true; // target right above/below: original computation
                Matrix4x4 m = Matrix4x4.TRS(pos, Quaternion.LookRotation(dir), Vector3.one);
                Vector4 local = t.InverseTransformPoint(projectileAimingPosition);
                local.w = 1f;
                __result = (Vector3)(m * local) + positionAdjustment;
                return false;
            }
            catch (Exception e)
            {
                if (aimErrors++ < 3) Log.LogError("Archers: aiming error, original computation used\n" + e);
                return true;
            }
        }
    }
}
