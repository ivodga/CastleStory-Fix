// Castle Story Fix - Better IA : sentinel pylon gem no longer turned off screen (Performance, off by default)
//
// The game sets the animators of world objects to "always animate" (AlwaysAnimate), even off screen. Only one type is
// kept here, because we can check that nothing reads what its animator moves:
//  - sentinel pylons and lanterns ("Sentinel Ward" controller, ≈ 10 in a game): their animations (read in the game
//    data) only turn the gem ("Gem" object) and change the glow (gem material, "Point light" light). The game code only
//    writes their parameters (WardController, WardActivationModifier, WardAttack: Active, Glow, Glow Amount, Speed,
//    Fire) and shoots from the position of the object itself, never from the gem.
// Here: these animators switch to "CullUpdateTransforms": off screen, Unity keeps advancing their states and writing
// the glow (light and material, visible even off screen), but no longer turns the gem, which cannot be seen. Turned
// back on on screen by Unity.
// Not kept (we cannot prove nothing reads their animator or what it moves): chopping block, forge, furnace, volume
// handles, selection circles, and anything touching units (the AI reads their animator).
// Off by default: Unity 5.6 decides "on screen" from the objects drawn under the animator; check in game that a
// pylon's gem does turn when it is on screen (and at the edge of the screen) before enabling it.
// Setting off: the animators changed here go back to "always animate".
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfWorldAnimatorsModule : MonoBehaviour
    {
        static readonly string[] controllers = { "Sentinel Ward" };
        static ConfigEntry<bool> active;
        static readonly List<Animator> changed = new List<Animator>();
        static int errors;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => { if (active.Value) All(); else RestoreAll(); };
            harmony = new Harmony("castlestoryfix.betteria.perf.animateursmonde");
            try
            {
                var post = new HarmonyMethod(typeof(PerfWorldAnimatorsModule), "RequestedPostfix");
                harmony.Patch(Fields.Need(typeof(WardController), "OnRequested", Type.EmptyTypes), postfix: post);
                harmony.Patch(Fields.Need(typeof(WardActivationModifier), "OnRequested", Type.EmptyTypes), postfix: post);
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Sentinel pylon gem: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void RequestedPostfix(MonoBehaviour __instance)
        {
            if (active == null || !active.Value || __instance == null) return;
            try { Set(__instance.GetComponent<Animator>()); }
            catch (Exception e) { if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Sentinel pylon gem: " + e.Message); }
        }

        static void Set(Animator a)
        {
            if (a == null || a.cullingMode != AnimatorCullingMode.AlwaysAnimate) return;
            RuntimeAnimatorController c = a.runtimeAnimatorController;
            if (c == null || Array.IndexOf(controllers, c.name) < 0) return;
            a.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            if (!changed.Contains(a)) changed.Add(a);
        }

        // setting turned on during a game: the pylons already there
        static void All()
        {
            try
            {
                foreach (WardController w in FindObjectsOfType<WardController>()) Set(w.GetComponent<Animator>());
                foreach (WardActivationModifier w in FindObjectsOfType<WardActivationModifier>()) Set(w.GetComponent<Animator>());
            }
            catch (Exception e) { if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Sentinel pylon gem: " + e.Message); }
        }

        static void RestoreAll()
        {
            foreach (Animator a in changed)
            {
                try { if (a != null && a.cullingMode == AnimatorCullingMode.CullUpdateTransforms) a.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
                catch { }
            }
            changed.Clear();
        }

        float nextCleanup;
        void Update()
        {
            if (changed.Count == 0) return;
            float now = Time.unscaledTime;
            if (now < nextCleanup) return;
            nextCleanup = now + 60f;
            changed.RemoveAll(a => a == null);
        }

        void OnDestroy()
        {
            try { RestoreAll(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
