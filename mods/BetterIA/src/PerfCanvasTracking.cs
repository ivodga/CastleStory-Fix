// Castle Story Fix - Better IA : label position written only when it changes (Performance)
//
// A visible label above a unit or a beacon follows its object: every frame, TransformConstraint.Constrain projects the
// object on screen and rewrites the position of the label content (ConstrainedContent, a nested canvas), rounded to
// the pixel. When neither the camera nor the object moves (beacons, buildings, idle units, still camera), it is the
// same position, but Unity does not compare: the write tells the canvas the element moved, and canvases are rebuilt
// before drawing.
// Here: the same computation as the game; the position is only written if it differs from the last one written, or if
// the content was moved since by something else (its position is no longer the one read back right after our write).
// Otherwise nothing is written: the on-screen position is the same. Only side effect lost: the content's
// Transform.hasChanged flag is not set back to true; no game or mod code reads it on these objects (only
// OverheadDisplay.RepositionOverheads, on the label root which this computation does not move, and VoxelTransform, on
// world objects, read it).
// Transpiler: the only "Transform.set_position" of Constrain is replaced; if there is not exactly one, nothing changes.
// Setting off: written every time, like the game.
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfCanvasTrackingModule : MonoBehaviour
    {
        struct Trace
        {
            internal Vector3 written;  // value requested by the game
            internal Vector3 readBack; // position read back right after the write
        }

        static ConfigEntry<bool> active;
        static bool on;
        static readonly Dictionary<Transform, Trace> traces = new Dictionary<Transform, Trace>(SameRef<Transform>.Instance);
        static readonly List<Transform> dead = new List<Transform>();
        static string failure;
        static int errors;
        float nextCleanup;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            active.SettingChanged += (s, e) => { on = active.Value; traces.Clear(); };
            harmony = new Harmony("castlestoryfix.betteria.perf.canevassuivi");
            MethodInfo m = null;
            try
            {
                m = Fields.Need(typeof(TransformConstraint), "Constrain", Type.EmptyTypes);
                failure = null;
                harmony.Patch(m, transpiler: new HarmonyMethod(typeof(PerfCanvasTrackingModule), "PositionTranspiler"));
                if (failure != null) throw new Exception(failure);
            }
            catch (Exception e)
            {
                on = false;
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Label position written when it changes: not hooked, game behaviour (" + e.GetBaseException().Message + ")");
            }
        }

        static IEnumerable<CodeInstruction> PositionTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo setPos = AccessTools.PropertySetter(typeof(Transform), "position");
            MethodInfo place = AccessTools.Method(typeof(PerfCanvasTrackingModule), "Place");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && Equals(list[i].operand, setPos)) n++;
            if (n != 1 || setPos == null || place == null)
            {
                failure = n + " position write(s) found, 1 expected";
                return list;
            }
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && Equals(list[i].operand, setPos))
                {
                    // same stack: (Transform, Vector3) -> nothing
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = place;
                }
            return list;
        }

        static bool Same(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; } // exact (not Unity's approximate equality)

        // Replaces "t.position = v" in TransformConstraint.Constrain.
        public static void Place(Transform t, Vector3 v)
        {
            if (!on) { t.position = v; return; } // t null: same exception as the game
            Trace tr;
            if (traces.TryGetValue(t, out tr) && Same(tr.written, v))
            {
                try { if (Same(t.position, tr.readBack)) return; } // nothing moved since our write: same result
                catch (Exception e) { if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Label position written when it changes: " + e.Message); }
            }
            t.position = v;
            tr.written = v;
            tr.readBack = t.position;
            traces[t] = tr;
        }

        void Update()
        {
            // destroyed labels (scene change...): forgotten
            float now = Time.unscaledTime;
            if (now < nextCleanup || traces.Count == 0) return;
            nextCleanup = now + 60f;
            dead.Clear();
            foreach (var kv in traces) if (kv.Key == null) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++) traces.Remove(dead[i]);
            dead.Clear();
        }

        void OnDestroy()
        {
            on = false;
            traces.Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
