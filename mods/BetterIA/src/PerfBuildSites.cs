// Castle Story Fix - Better IA : build-site menu refreshed once per frame (Performance)
//
// For each blueprint block tracked, removed or built, the game notifies the Lua (Project.SignalCommitmentChange): the
// game menu then refreshes its 4 build-site buttons, about 0.8 ms per call (measured: 21 ms of Lua for a 27-block
// blueprint, hundreds of ms for a large blueprint placed or cancelled at once). The only listener (GameMenu.lua,
// hk_OnSetStatus) ignores the project it receives and reads the current state again.
// Here: the calls of a same frame are grouped, then made at the end of the frame (LateUpdate, also when paused), once
// per project, in the order of the first call. A project deleted meanwhile is ignored. The menu therefore shows the
// end-of-frame state, the same as the game after its last call (a call made after this LateUpdate, by another
// LateUpdate, goes to the next frame). Only the UI Lua listens to this signal (grep: no C# listener, no mod), and it
// only redraws 4 buttons. Nothing is sent over the network.
// The deferred call goes through SignalCommitmentChange again: the Debug Tools timer still measures it.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Game.AI;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfBuildSitesModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static bool hooked, flushing;
        static List<Project> pending = new List<Project>();
        static List<Project> work = new List<Project>();
        static readonly HashSet<Project> queued = new HashSet<Project>(SameRef<Project>.Instance);
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.chantiers");
            try
            {
                harmony.Patch(Fields.Need(typeof(Project), "SignalCommitmentChange", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfBuildSitesModule), "SignalPrefix"));
                hooked = true;
            }
            catch (Exception e)
            {
                hooked = false;
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Grouped build-site menu: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static bool SignalPrefix(Project __instance)
        {
            if (flushing || active == null || !active.Value || ReferenceEquals(__instance, null)) return true;
            if (queued.Add(__instance)) pending.Add(__instance);
            return false;
        }

        void LateUpdate()
        {
            Flush();
        }

        static void Flush()
        {
            if (pending.Count == 0) return;
            // swap the lists: a call made during the dispatch (Lua listener) goes straight through (flushing)
            List<Project> list = pending;
            pending = work;
            work = list;
            queued.Clear();
            flushing = true;
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    Project p = list[i];
                    bool alive;
                    try { alive = p != null && p.IsStillAlive; } catch { alive = false; }
                    if (!alive) continue;
                    try { p.SignalCommitmentChange(); }
                    catch (Exception e) { BetterIAPlugin.Log.LogWarning("Grouped build-site menu: " + e.Message); }
                }
            }
            finally
            {
                flushing = false;
                list.Clear();
            }
        }

        void OnDestroy()
        {
            // pending calls made right away, before handing back to the game
            try { if (hooked) Flush(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            pending.Clear(); work.Clear(); queued.Clear();
            hooked = false;
        }
    }
}
