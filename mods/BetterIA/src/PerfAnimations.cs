// Castle Story Fix - Better IA: lighter animation tracking (Performance, host)
//
// On the host, at every AI tick (50 per second), AnimatorTracker updates each of a unit's 64 "tracked states"
// (AnimatorStateProgress: started, finished, looped, in transition), and each one reads the Animator 1 to 4 times
// (GetCurrentAnimatorStateInfo, IsInTransition). The Bricktron prefab also carries twice the component that creates
// these states (GridLocomotionControllerInterface): 128 tracked states per Bricktron, 64 of which nobody reads (the
// whole game takes the first component, GetComponent).
//  1. Update: the Animator is read once per layer per tick, then the logic of each state is replayed
//     identically on these values (the Animator does not advance during the loop and updating a state does not touch
//     the Animator): same flags, same times, in the same order.
//  2. Duplicate: during the Awake of the 2nd component (the one GetComponent does not return), its states are no
//     longer registered with the tracker. The component keeps all its fields (nothing becomes empty), only its states
//     are no longer updated. The kept component is chosen as the game chooses it (GetComponent), not by state name:
//     the Awake order changes nothing. Applies to units spawned after the setting is turned on.
// Nothing is sent on the network (these states only serve the host's AI).
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfAnimationsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<AnimatorTracker, List<AnimatorStateProgress>> statesOf;
        static Func<AnimatorStateProgress, Animator> animOf;
        static Func<AnimatorStateProgress, int> layerOf;
        static Func<AnimatorStateProgress, float> timeOf;
        static Action<AnimatorStateProgress, float> setTime;

        const int MaxLayers = 16;
        static readonly AnimatorStateInfo[] infos = new AnimatorStateInfo[MaxLayers];
        static readonly bool[] haveInfo = new bool[MaxLayers];
        static readonly sbyte[] inTransition = new sbyte[MaxLayers]; // -1: not read yet
        static bool trackerHooked;

        static int duplicateAwake; // > 0: Awake of the 2nd GridLocomotionControllerInterface in progress
        Harmony harmony, dupHarmony;

        void Awake()
        {
            active = ModSettings.Perf;

            // 1. update of the tracked states
            harmony = new Harmony("castlestoryfix.betteria.perf.animations");
            try
            {
                statesOf = Fields.Getter<AnimatorTracker, List<AnimatorStateProgress>>("States");
                animOf = Fields.Getter<AnimatorStateProgress, Animator>("animator");
                layerOf = Fields.Getter<AnimatorStateProgress, int>("layer");
                timeOf = Fields.Getter<AnimatorStateProgress, float>("time");
                setTime = Fields.Setter<AnimatorStateProgress, float>("time");
                // accessors tried on a dummy state (no Animator, no tracker)
                var probe = new AnimatorStateProgress(null, 3, "CastleStoryFix.Probe", null);
                setTime(probe, 0.25f);
                if (layerOf(probe) != 3 || timeOf(probe) != 0.25f || !ReferenceEquals(animOf(probe), null))
                    throw new Exception("inconsistent field access");
                harmony.Patch(Fields.Need(typeof(AnimatorTracker), "BrixFixedUpdate", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfAnimationsModule), "TrackerPrefix"));
                trackerHooked = true;
            }
            catch (Exception e)
            {
                trackerHooked = false;
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter animation tracking: single read not hooked, game behaviour (" + e.Message + ")");
            }

            // 2. states of the duplicate component not registered
            dupHarmony = new Harmony("castlestoryfix.betteria.perf.animations.doublon");
            try
            {
                dupHarmony.Patch(Fields.Need(typeof(AnimatorTracker), "Add", new[] { typeof(AnimatorStateProgress) }),
                    prefix: new HarmonyMethod(typeof(PerfAnimationsModule), "AddPrefix"));
                dupHarmony.Patch(Fields.Need(typeof(GridLocomotionControllerInterface), "Awake", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfAnimationsModule), "AwakePrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfAnimationsModule), "AwakeFinalizer"));
            }
            catch (Exception e)
            {
                duplicateAwake = 0;
                try { dupHarmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter animation tracking: Bricktron duplicate not handled, game behaviour (" + e.Message + ")");
            }
        }

        // ---- 2. duplicate -----------------------------------------------------------------------------------------

        static void AwakePrefix(GridLocomotionControllerInterface __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (active == null || !active.Value || __instance == null) return;
                GridLocomotionControllerInterface first = __instance.GetComponent<GridLocomotionControllerInterface>();
                if (first != null && !ReferenceEquals(first, __instance)) { duplicateAwake++; __state = true; }
            }
            catch { }
        }

        static Exception AwakeFinalizer(Exception __exception, bool __state)
        {
            if (__state && duplicateAwake > 0) duplicateAwake--;
            return __exception;
        }

        static bool AddPrefix()
        {
            return duplicateAwake <= 0;
        }

        // ---- 1. update ------------------------------------------------------------------------------------------

        static bool TrackerPrefix(AnimatorTracker __instance)
        {
            if (active == null || !active.Value) return true;
            List<AnimatorStateProgress> states = statesOf(__instance);
            if (states == null) return true;
            int n = states.Count;
            if (n == 0) return false;
            AnimatorStateProgress s0 = states[0];
            if (s0 == null) return true;
            Animator a = animOf(s0);
            if (a == null) return true; // Animator destroyed: the game does as before (and reports its error)
            for (int l = 0; l < MaxLayers; l++) { haveInfo[l] = false; inTransition[l] = -1; }

            for (int i = 0; i < n; i++)
            {
                AnimatorStateProgress s = states[i];
                int layer = layerOf(s);
                if (!ReferenceEquals(animOf(s), a) || layer < 0 || layer >= MaxLayers)
                {
                    s.Update(); // unexpected case: the game's update for this state
                    continue;
                }
                // AnimatorStateProgress.Update, replayed with the layer's reads
                s.Started = false;
                s.Finished = false;
                s.Looped = false;
                s.Transiting = false;
                if (!haveInfo[layer]) { infos[layer] = a.GetCurrentAnimatorStateInfo(layer); haveInfo[layer] = true; }
                bool isActive = infos[layer].fullPathHash == s.StateHash;
                if (s.Running)
                {
                    if (!isActive)
                    {
                        s.Running = false;
                        s.Finished = true;
                    }
                    else
                    {
                        if (inTransition[layer] < 0) inTransition[layer] = (sbyte)(a.IsInTransition(layer) ? 1 : 0);
                        if (inTransition[layer] == 1)
                        {
                            s.Transiting = true;
                        }
                        else
                        {
                            float nt = infos[layer].normalizedTime;
                            float frac = nt - Mathf.Floor(nt);
                            if (timeOf(s) > frac) s.Looped = true;
                        }
                    }
                }
                else if (isActive)
                {
                    s.Started = true;
                    s.Running = true;
                    float nt = infos[layer].normalizedTime;
                    float frac = nt - Mathf.Floor(nt);
                    setTime(s, frac);
                }
            }
            return false;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            try { if (dupHarmony != null) dupHarmony.UnpatchSelf(); } catch { }
            duplicateAwake = 0;
            trackerHooked = false;
        }
    }
}
