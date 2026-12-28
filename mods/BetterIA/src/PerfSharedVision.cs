// Castle Story Fix - Better IA: lighter shared faction vision (Performance)
//
// The game (SharedFactionVision, one step per faction per frame) looks, for each enemy or neutral unit
// of a "partially seen" group, for an allied unit that sees it: RefreshActiveCollisionsEnumerator.
// AssignCollisionsFromPartialGroup walks the allied visions and, for each one, reads its position again through
// "vision.transform.position" (two engine calls), for every group and every enemy tested: the same vision
// is read dozens of times in the same step. Measured: SharedFactionVision.BrixUpdate 1.1 to 2.6 ms per frame.
//
// Here: within one call to RefreshActiveCollisionsEnumerator.MoveNext (one step), a vision's position is
// read from the engine only once, then taken from memory. Nothing else changes: the rest of the code (loops,
// order, distance, comparison) is the game's, only the ".transform.position" instruction of a vision is
// replaced (transpiler) in the only two methods that read it: AssignCollisionsFromPartialGroup (list of
// visions at the group edge) and IsInRange(Vector3, LocalFactionVision) (called by the "who sees me" search).
//
// PROOF OF EQUIVALENCE:
//  1. These two reads only happen during RefreshActiveCollisionsEnumerator.MoveNext, step 2 (only caller
//     of AssignCollisionsFromPartialGroup; IsInRange is only called by it). The memory is only used during
//     this call (flag set by a prefix, cleared by a finalizer even on exception) and emptied on each call.
//  2. During this call, nothing moves: it is synchronous code on the main thread, with no physics or animation, and
//     the only functions called (IsNullOrReleased, IsResponsibleForVision, TrackingRegistry.IsInAtLeastPartialRange,
//     lists, error log) move no object. A second read of transform.position would therefore return
//     exactly the same Vector3 (same bits): the memory gives the same result, and every computation that follows
//     (subtraction, sqrMagnitude, comparison, XYZ.FromVector3) is the game's instructions, unchanged.
//  3. Reading a position has no side effect; reading fewer changes nothing else.
//  4. Destroyed or null vision: the first read always goes through the engine (transform), which throws the same
//     exception as before at the same place; a value enters memory only after a successful read, and an object
//     cannot be destroyed during the call (Destroy is deferred to the end of the frame).
//  5. Outside the step, or setting off: direct read "v.transform.position", like the game.
// No other mod changes SharedFactionVision (AdvancedFogOfWar and ProgressionRework patch LocalFactionVision,
// outside this computation). Nothing is sent on the network; the result (who sees whom, at the same moment) is identical.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using Brix.Game;
using Brix.Game.Components;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfSharedVisionModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static bool on;          // copy of the setting, read again every frame
        static bool inside;      // during RefreshActiveCollisionsEnumerator.MoveNext
        static int patched;      // reads replaced (2 expected)
        static readonly Dictionary<LocalFactionVision, Vector3> positions = new Dictionary<LocalFactionVision, Vector3>(256, SameRef<LocalFactionVision>.Instance);
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.visionpartagee");
            try
            {
                Type en = typeof(SharedFactionVision).GetNestedType("RefreshActiveCollisionsEnumerator", BindingFlags.Public | BindingFlags.NonPublic);
                if (en == null) throw new Exception("RefreshActiveCollisionsEnumerator not found");
                MethodInfo moveNext = Fields.Need(en, "MoveNext", Type.EmptyTypes);
                MethodInfo partial = Fields.Need(en, "AssignCollisionsFromPartialGroup");
                MethodInfo inRange = Fields.Need(en, "IsInRange", new[] { typeof(Vector3), typeof(LocalFactionVision) });
                HarmonyMethod tr = new HarmonyMethod(typeof(PerfSharedVisionModule), "Transpiler");
                patched = 0;
                harmony.Patch(partial, transpiler: tr);
                harmony.Patch(inRange, transpiler: tr);
                if (patched != 2) throw new Exception(patched + " position read(s) replaced, 2 expected");
                harmony.Patch(moveNext, prefix: new HarmonyMethod(typeof(PerfSharedVisionModule), "MoveNextPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfSharedVisionModule), "MoveNextFinalizer"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter faction vision: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void Update()
        {
            on = active != null && active.Value;
        }

        void OnDestroy()
        {
            on = false;
            inside = false;
            positions.Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        static void MoveNextPrefix()
        {
            inside = on;
            if (positions.Count > 0) positions.Clear();
        }

        static void MoveNextFinalizer()
        {
            inside = false;
            if (positions.Count > 0) positions.Clear();
        }

        // Replaces "v.transform.position" (v: LocalFactionVision) with Pos(v).
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getTransform = AccessTools.PropertyGetter(typeof(Component), "transform");
            MethodInfo getPosition = AccessTools.PropertyGetter(typeof(Transform), "position");
            MethodInfo pos = AccessTools.Method(typeof(PerfSharedVisionModule), "Pos");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i + 1 < list.Count; i++)
            {
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && Equals(list[i].operand, getTransform)
                    && (list[i + 1].opcode == OpCodes.Callvirt || list[i + 1].opcode == OpCodes.Call) && Equals(list[i + 1].operand, getPosition)
                    && i > 0 && LoadsVision(list[i - 1]))
                {
                    var call = new CodeInstruction(OpCodes.Call, pos);
                    call.labels.AddRange(list[i].labels);
                    call.blocks.AddRange(list[i].blocks);
                    var nop = new CodeInstruction(OpCodes.Nop);
                    nop.labels.AddRange(list[i + 1].labels);
                    nop.blocks.AddRange(list[i + 1].blocks);
                    list[i] = call;
                    list[i + 1] = nop;
                    n++;
                }
            }
            if (n != 1) throw new Exception(n + " vision position read(s) found in a method, 1 expected");
            patched++;
            return list;
        }

        // The object read really is a LocalFactionVision (argument or local of this type, or a call that returns one).
        static bool LoadsVision(CodeInstruction ci)
        {
            OpCode op = ci.opcode;
            if (op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_S || op == OpCodes.Ldarg) return true; // IsInRange: argument v
            if (op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3) return true;
            if (op == OpCodes.Ldloc_S || op == OpCodes.Ldloc)
            {
                LocalBuilder lb = ci.operand as LocalBuilder;
                return lb == null || lb.LocalType == typeof(LocalFactionVision);
            }
            return false;
        }

        // Same value as v.transform.position; read once per step during MoveNext.
        static Vector3 Pos(LocalFactionVision v)
        {
            if (!inside || ReferenceEquals(v, null)) return v.transform.position; // null: same exception as the game
            Vector3 p;
            if (positions.TryGetValue(v, out p)) return p;   // reference equality, no engine call
            p = v.transform.position;   // destroyed vision: same exception as the game, nothing is remembered
            positions[v] = p;
            return p;
        }
    }
}
