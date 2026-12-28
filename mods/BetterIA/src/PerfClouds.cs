// Castle Story Fix - Better IA: distant clouds rotated by a single script (Performance)
//
// The game sky holds about 800 distant clouds (DistantClouds), each with its own Rotate script that spins it
// (transform.Rotate by Speed degrees) in FixedUpdate, 50 times per second: 40,000 script calls
// per second just for scenery.
// Here: each active Rotate (Speed != 0) is disabled and this module does exactly the same rotations, in the same
// FixedUpdate, in a single loop: same axes, same order (up, forward, right), same speed read every tick,
// nothing if the object is inactive (like Unity, which does not call FixedUpdate on an inactive object). The image is
// identical; only the cost of the 800 separate script calls goes away. No effect on the game or the network (local scenery).
// Setting off (or mod unloaded): each taken Rotate is re-enabled and spins its clouds itself.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfCloudsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static PerfCloudsModule inst;
        Harmony harmony;

        struct Entry { public Rotate r; public Transform t; public GameObject go; }
        static readonly List<Entry> entries = new List<Entry>(1024);
        static readonly HashSet<Rotate> taken = new HashSet<Rotate>(new RefEq());

        sealed class RefEq : IEqualityComparer<Rotate>
        {
            public bool Equals(Rotate a, Rotate b) { return ReferenceEquals(a, b); }
            public int GetHashCode(Rotate o) { return RuntimeHelpers.GetHashCode(o); }
        }

        void Awake()
        {
            inst = this;
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.nuages");
            try
            {
                harmony.Patch(Fields.Need(typeof(Rotate), "Start", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(PerfCloudsModule), "StartPostfix"));
                active.SettingChanged += OnSetting;
                if (active.Value) TakeExisting();
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                ReleaseAll();
                BetterIAPlugin.Log.LogWarning("Distant clouds rotated by a single script: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void OnSetting(object s, EventArgs e)
        {
            try { if (active.Value) TakeExisting(); else ReleaseAll(); }
            catch (Exception ex) { BetterIAPlugin.Log.LogWarning("Distant clouds: " + ex.Message); }
        }

        // The game's Rotate.Start: disables itself if Speed == 0. Otherwise, its rotation is taken over.
        static void StartPostfix(Rotate __instance)
        {
            try
            {
                if (inst == null || active == null || !active.Value) return;
                Take(__instance);
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Distant clouds: " + e.Message); }
        }

        static void Take(Rotate r)
        {
            if (r == null || !r.enabled || taken.Contains(r)) return;
            entries.Add(new Entry { r = r, t = r.transform, go = r.gameObject });
            taken.Add(r);
            r.enabled = false;
        }

        // Setting turned on during a game: Rotates already started (inactive objects keep their own script).
        static void TakeExisting()
        {
            Rotate[] all = FindObjectsOfType<Rotate>();
            for (int i = 0; i < all.Length; i++)
                if (all[i].enabled && all[i].Speed != 0f) Take(all[i]);
        }

        static void ReleaseAll()
        {
            for (int i = 0; i < entries.Count; i++)
            {
                Rotate r = entries[i].r;
                try { if (r != null) r.enabled = true; } catch { }
            }
            entries.Clear();
            taken.Clear();
        }

        // Same work as Rotate.FixedUpdate, for all taken clouds.
        void FixedUpdate()
        {
            if (entries.Count == 0) return;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                Entry e = entries[i];
                try
                {
                    if (e.r == null)
                    {
                        taken.Remove(e.r);
                        int last = entries.Count - 1;
                        entries[i] = entries[last];
                        entries.RemoveAt(last);
                        continue;
                    }
                    if (!e.go.activeInHierarchy) continue;
                    Rotate r = e.r;
                    float speed = r.Speed;
                    if (r.Up) e.t.Rotate(Vector3.up, speed);
                    if (r.Forward) e.t.Rotate(Vector3.forward, speed);
                    if (r.Right) e.t.Rotate(Vector3.right, speed);
                }
                catch (Exception) { }
            }
        }

        void OnDestroy()
        {
            try { if (active != null) active.SettingChanged -= OnSetting; } catch { }
            try { ReleaseAll(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            if (inst == this) inst = null;
        }
    }
}
