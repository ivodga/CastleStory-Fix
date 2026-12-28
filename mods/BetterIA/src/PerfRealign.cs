// Castle Story Fix - Better IA: UI elements that follow an object realigned once less per frame (Performance)
//
// A UI element that follows an object and trims or clamps at the screen edge (LayoutElementWidgetComponent
// "trimmed" or "clamped") redoes its whole computation (tracked position, trimming, clamping, rotation: TrimAndClamp)
// up to 5 times per frame: in its Update, at the game's Update signal, in its LateUpdate, at the LateUpdate signal and
// at end of frame. Measured in a game: ~0.42 ms per pass, ~2 ms per frame for a single element.
// What is displayed is the result of the last pass before rendering (LateUpdate); the two passes of the Update
// phase are always redone right after, in LateUpdate, with the same computations: their result is overwritten before
// the frame.
// Here: the two Update-phase passes ("Update" and "UpdateSignal") are skipped; those of LateUpdate, end of
// frame and OnEnable stay. Safeguards:
//  - elements in "once" mode (_trimOnce, _clampOnce): never skipped (the pass counts);
//  - if tracking stops in the frame after a skipped pass (EndTrimming / EndClamping, e.g. the element is hidden),
//    the skipped pass is done right before stopping, so the element stays where the game would have left it (computed
//    a bit later in the frame than the game, with the current settings); unless the stop comes from a
//    refresh that just hid the element (Refresh, element turned inactive): nothing visible to redo;
//  - the game's LateUpdate signal must be on (flag _trimpAndClamp_LateUpdateSignal), otherwise nothing is hooked.
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Brix.UI.Builder.Widget;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfRealignModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<LayoutElementWidgetComponent, bool> trimOnce, clampOnce, rotOnce, rotDone;
        static Action<LayoutElementWidgetComponent, string> trimAndClamp;
        // elements with a skipped pass, with the frame (Time.frameCount) of the skip
        static readonly Dictionary<LayoutElementWidgetComponent, int> skipped = new Dictionary<LayoutElementWidgetComponent, int>(SameRef<LayoutElementWidgetComponent>.Instance);
        static LayoutElementWidgetComponent destroying, refreshing;
        static bool replaying;
        static int errors;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => skipped.Clear();
            harmony = new Harmony("castlestoryfix.betteria.perf.recalage");
            try
            {
                var t = typeof(LayoutElementWidgetComponent);
                FieldInfo flag = AccessTools.Field(t, "_trimpAndClamp_LateUpdateSignal");
                if (flag == null || !flag.IsStatic || flag.FieldType != typeof(bool)) throw new Exception("_trimpAndClamp_LateUpdateSignal not found");
                if (!(bool)flag.GetValue(null)) throw new Exception("the game's LateUpdate pass is off");
                trimOnce = Fields.Getter<LayoutElementWidgetComponent, bool>("_trimOnce");
                clampOnce = Fields.Getter<LayoutElementWidgetComponent, bool>("_clampOnce");
                // rotation tracked "once": frozen at the first pass, which must therefore not be skipped
                rotOnce = Fields.Getter<LayoutElementWidgetComponent, bool>("_rotTrackOnce");
                rotDone = Fields.Getter<LayoutElementWidgetComponent, bool>("_hasRotTracked");
                if (rotOnce == null || rotDone == null) throw new Exception("_rotTrackOnce / _hasRotTracked not found");
                trimAndClamp = Fields.Method<Action<LayoutElementWidgetComponent, string>>(t, "TrimAndClamp", new[] { typeof(string) });
                var end = new HarmonyMethod(typeof(PerfRealignModule), "EndPrefix");
                harmony.Patch(Fields.Need(t, "EndTrimming", Type.EmptyTypes), prefix: end);
                harmony.Patch(Fields.Need(t, "EndClamping", Type.EmptyTypes), prefix: end);
                harmony.Patch(Fields.Need(t, "Refresh", new[] { typeof(Brix.UI.Builder.Menu.IWidget) }),
                    prefix: new HarmonyMethod(typeof(PerfRealignModule), "RefreshPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfRealignModule), "RefreshFinalizer"));
                harmony.Patch(Fields.Need(t, "OnDestroy", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfRealignModule), "DestroyPrefix"),
                    postfix: new HarmonyMethod(typeof(PerfRealignModule), "DestroyPostfix"));
                // last: without the safeguards above, nothing is skipped
                harmony.Patch(Fields.Need(t, "TrimAndClamp", new[] { typeof(string) }),
                    prefix: new HarmonyMethod(typeof(PerfRealignModule), "PassPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("UI elements realigned once less: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static bool PassPrefix(LayoutElementWidgetComponent __instance, string info)
        {
            if (replaying || active == null || !active.Value) return true;
            if (info == "Update" || info == "UpdateSignal")
            {
                if (trimOnce(__instance) || clampOnce(__instance) || (rotOnce(__instance) && !rotDone(__instance))) return true;
                skipped[__instance] = Time.frameCount;
                return false;
            }
            // LateUpdate, end-of-frame or OnEnable pass: the one that counts, the skip is caught up
            if (skipped.Count > 0) skipped.Remove(__instance);
            return true;
        }

        // Tracking stops: if a pass was skipped in this frame and not caught up yet, it is done now.
        static void EndPrefix(LayoutElementWidgetComponent __instance)
        {
            if (skipped.Count == 0) return;
            int frame;
            if (!skipped.TryGetValue(__instance, out frame)) return;
            skipped.Remove(__instance);
            if (frame != Time.frameCount || ReferenceEquals(__instance, destroying)) return;
            if (ReferenceEquals(__instance, refreshing) && !__instance.gameObject.activeSelf) return;
            try
            {
                replaying = true;
                trimAndClamp(__instance, "UpdateSignal");
            }
            catch (Exception e)
            {
                if (errors++ < 3) BetterIAPlugin.Log.LogWarning("UI elements realigned once less: " + e.Message);
            }
            finally { replaying = false; }
        }

        static void RefreshPrefix(LayoutElementWidgetComponent __instance, out LayoutElementWidgetComponent __state)
        {
            __state = refreshing;
            // Refresh may change the tracked target then stop tracking: this frame's skipped pass is
            // replayed first, with the state it had in the game (otherwise the element would stay at its old position)
            int frame;
            if (skipped.Count > 0 && skipped.TryGetValue(__instance, out frame))
            {
                skipped.Remove(__instance);
                if (frame == Time.frameCount)
                {
                    try { replaying = true; trimAndClamp(__instance, "UpdateSignal"); }
                    catch (Exception e) { if (errors++ < 3) BetterIAPlugin.Log.LogWarning("UI elements realigned once less: " + e.Message); }
                    finally { replaying = false; }
                }
            }
            refreshing = __instance;
        }

        static Exception RefreshFinalizer(Exception __exception, LayoutElementWidgetComponent __state)
        {
            refreshing = __state;
            return __exception;
        }

        static void DestroyPrefix(LayoutElementWidgetComponent __instance) { destroying = __instance; }

        static void DestroyPostfix(LayoutElementWidgetComponent __instance)
        {
            destroying = null;
            skipped.Remove(__instance);
        }

        void OnDestroy()
        {
            skipped.Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
