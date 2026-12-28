// Castle Story Fix - Better IA: animator of hidden labels turned off (Performance)
//
// Each unit or building with a label (name, bubble, icon...) carries an "Overhead" object (OverheadDisplay).
// Its root has an Animator (controller "OverheadAnimationController", ~230 active in a game) that Unity evaluates
// every frame, even when the label is hidden (OverheadDisplay.Show(false): transparency 0).
// Controller content (read from the game data): two empty states (no animation) including the start state, and two
// animation states only reached through the "Show" / "Hide" triggers. No code of the game, Lua or
// mods sends these triggers to this animator (ThoughtBubble.SetTrigger targets the bubble's animator, another
// object): the animator stays in its empty start state, it does nothing visible.
// Here: when the label is hidden, its root animator is turned off if it is in an empty state, with no transition in
// progress (otherwise: at the end of the animation, checked twice per second). It is turned back on as soon as the
// label shows (OverheadDisplay.Show(true)). In Unity 5.6, an animator turned back on restarts from its start state,
// which is exactly the one it was in: nothing changes on screen.
// Only the label's root animator is touched, and only if it has this controller; the animators of the lines
// (name, bubble) are not. Setting off: all those turned off here are turned back on.
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.NewUI.OverheadDisplay;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLabelAnimatorsModule : MonoBehaviour
    {
        const string Controller = "OverheadAnimationController";

        sealed class State
        {
            internal Animator anim;   // null: no root animator with this controller, nothing to do
            internal bool hidden;     // last Show received: false (hidden)
            internal bool off;        // turned off by us
        }

        static ConfigEntry<bool> active;
        static readonly Dictionary<OverheadDisplay, State> states = new Dictionary<OverheadDisplay, State>(SameRef<OverheadDisplay>.Instance);
        static readonly List<OverheadDisplay> pending = new List<OverheadDisplay>();
        static readonly List<OverheadDisplay> dead = new List<OverheadDisplay>();
        static int errors;
        float next;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => { if (!active.Value) TurnAllBackOn(); };
            harmony = new Harmony("castlestoryfix.betteria.perf.animetiquettes");
            try
            {
                harmony.Patch(Fields.Need(typeof(OverheadDisplay), "Show", new[] { typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(PerfLabelAnimatorsModule), "ShowPostfix"));
                harmony.Patch(Fields.Need(typeof(OverheadDisplay), "OnDestroy", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(PerfLabelAnimatorsModule), "ForgetPostfix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Animator of hidden labels turned off: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static State StateOf(OverheadDisplay d)
        {
            State e;
            if (states.TryGetValue(d, out e)) return e;
            e = new State();
            Animator a = d.GetComponent<Animator>();
            RuntimeAnimatorController c = a != null ? a.runtimeAnimatorController : null;
            if (c != null && c.name == Controller) e.anim = a;
            states[d] = e;
            return e;
        }

        // empty state (no animation playing), no transition: turning off changes nothing. Inactive object (in the pool):
        // Unity does not evaluate the animator and resets it to its start state when the object comes back, it can be
        // turned off too (and it is not queried: Unity would complain about an animator that is not playing).
        static bool AtRest(Animator a)
        {
            if (!a.gameObject.activeInHierarchy) return true;
            return !a.IsInTransition(0) && a.GetCurrentAnimatorClipInfoCount(0) == 0;
        }

        static void ShowPostfix(OverheadDisplay __instance, bool value)
        {
            try
            {
                if (__instance == null) return;
                if (active == null || !active.Value)
                {
                    State x;
                    if (states.TryGetValue(__instance, out x)) TurnBackOn(x);
                    return;
                }
                State e = StateOf(__instance);
                e.hidden = !value;
                if (e.anim == null) return;
                if (value) { TurnBackOn(e); return; }
                if (e.off || !e.anim.enabled) return; // already off (by us, or by someone else: left alone)
                if (AtRest(e.anim)) { e.anim.enabled = false; e.off = true; }
                else if (!pending.Contains(__instance)) pending.Add(__instance);
            }
            catch (Exception ex)
            {
                if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Animator of hidden labels turned off: " + ex.Message);
            }
        }

        static void TurnBackOn(State e)
        {
            if (!e.off) return;
            e.off = false;
            if (e.anim != null) e.anim.enabled = true;
        }

        static void ForgetPostfix(OverheadDisplay __instance)
        {
            states.Remove(__instance);
            pending.Remove(__instance);
        }

        void Update()
        {
            if (pending.Count == 0 && states.Count == 0) return;
            float now = Time.unscaledTime;
            if (now < next) return;
            next = now + 0.5f;
            try
            {
                // labels hidden during an animation: turned off once the animation is over
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    OverheadDisplay d = pending[i];
                    State e;
                    if (d == null || !states.TryGetValue(d, out e) || e.anim == null || !e.hidden || e.off || !active.Value)
                    {
                        pending.RemoveAt(i);
                        continue;
                    }
                    if (!e.anim.enabled) { pending.RemoveAt(i); continue; }
                    if (AtRest(e.anim)) { e.anim.enabled = false; e.off = true; pending.RemoveAt(i); }
                }
                // labels destroyed without OnDestroy seen (scene change): forgotten
                if (now >= nextCleanup)
                {
                    nextCleanup = now + 60f;
                    dead.Clear();
                    foreach (var kv in states) if (kv.Key == null) dead.Add(kv.Key);
                    foreach (var d in dead) states.Remove(d);
                    dead.Clear();
                }
            }
            catch (Exception ex)
            {
                if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Animator of hidden labels turned off: " + ex.Message);
            }
        }
        float nextCleanup;

        static void TurnAllBackOn()
        {
            foreach (var kv in states)
            {
                try { if (kv.Key != null) TurnBackOn(kv.Value); } catch { }
            }
            states.Clear();
            pending.Clear();
        }

        void OnDestroy()
        {
            try { TurnAllBackOn(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
