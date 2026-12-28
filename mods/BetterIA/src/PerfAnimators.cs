// Castle Story Fix - Better IA : empty animators turned off (Performance)
//
// Measured in a game (display census, Debug Tools): ~400 active animators with no controller and no skeleton, almost
// all on planks ("Plank" object of wood resources). An Animator without a controller animates nothing, but Unity keeps
// it in its list of animators to update every frame.
// Here: an active Animator without controller AND without avatar is disabled (when a game loads, then every 2 min for
// new objects). Turned-off templates (the game's prefabs) are too, so their copies are born turned off. If the game
// later gives one of them a controller, it is turned back on at the next check (every 10 s).
// Setting off: all those turned off here are turned back on.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Configuration;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfAnimatorsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static readonly List<Animator> off = new List<Animator>(1024);
        static readonly HashSet<int> offIds = new HashSet<int>();
        float nextScan, nextCheck;
        bool wasReady, firstDone;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => { if (!active.Value) RestoreAll(); else { nextScan = 0f; firstDone = false; } };
        }

        void Update()
        {
            try
            {
                if (!active.Value) return;
                bool ready = false;
                try { ready = Brix.Audio.SoundEngine.GameIsReady; } catch { }
                if (!ready) { if (wasReady) { off.Clear(); offIds.Clear(); } wasReady = false; firstDone = false; return; }
                wasReady = true;
                float now = Time.realtimeSinceStartup;
                if (!firstDone || now >= nextScan)
                {
                    Scan(!firstDone);
                    firstDone = true;
                    nextScan = now + 120f;
                }
                if (now >= nextCheck) { nextCheck = now + 10f; Check(); }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Empty animators turned off: " + e.Message); }
        }

        static bool Empty(Animator a) { return a.runtimeAnimatorController == null && a.avatar == null; }

        static void Scan(bool all)
        {
            var sw = Stopwatch.StartNew();
            int n = 0;
            // on the first pass: also inactive objects and templates (future copies are born turned off)
            Animator[] list = all ? Resources.FindObjectsOfTypeAll<Animator>() : FindObjectsOfType<Animator>();
            foreach (Animator a in list)
            {
                if (a == null || !a.enabled || !Empty(a)) continue;
                if ((a.hideFlags & HideFlags.HideAndDontSave) != 0) continue;
                a.enabled = false;
                if (offIds.Add(a.GetInstanceID())) off.Add(a);
                n++;
            }
            if (n > 0 || all)
                BetterIAPlugin.Log.LogInfo("Empty animators turned off: " + n + " more (" + off.Count + " in total) in " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
        }

        // a turned-off animator that got a controller in the meantime is turned back on; destroyed ones are forgotten
        static void Check()
        {
            for (int i = off.Count - 1; i >= 0; i--)
            {
                Animator a = off[i];
                if (a == null) { off.RemoveAt(i); continue; }
                if (!Empty(a)) { a.enabled = true; offIds.Remove(a.GetInstanceID()); off.RemoveAt(i); }
            }
            if (offIds.Count > off.Count * 2 + 64) { offIds.Clear(); foreach (var a in off) offIds.Add(a.GetInstanceID()); }
        }

        static void RestoreAll()
        {
            foreach (Animator a in off) if (a != null) a.enabled = true;
            off.Clear(); offIds.Clear();
        }

        void OnDestroy() { RestoreAll(); }
    }
}
