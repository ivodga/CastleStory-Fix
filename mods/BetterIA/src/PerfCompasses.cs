// Castle Story Fix - Better IA : no compass created only to be destroyed (Performance)
//
// When a Bricktron enters the screen or is deselected, the game removes its screen-edge compass
// (CompassDriverBricktron.DisableCompass). If it has none, it first creates one (Object.Instantiate, added to its
// group), then removes it from the group and destroys it right away: in the end nothing changed. A pan or a mass
// deselection does tens to hundreds of them in the same frame.
// Here: without an existing compass for this Bricktron there is nothing to remove, the call does nothing. With a
// compass, the game does as before. Local display only.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.NewUI.Compass;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfCompassesModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<CompassDriver, CompassDispenser> dispenserOf;
        static Func<CompassDispenser, Dictionary<GameObject, SoloCompass>> soloMapOf;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.boussoles");
            try
            {
                dispenserOf = Fields.Getter<CompassDriver, CompassDispenser>("dispenser");
                soloMapOf = Fields.Getter<CompassDispenser, Dictionary<GameObject, SoloCompass>>("m_GoSoloCompassMap");
                harmony.Patch(Fields.Need(typeof(CompassDriverBricktron), "DisableCompass", new[] { typeof(Labor) }),
                    prefix: new HarmonyMethod(typeof(PerfCompassesModule), "DisablePrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Compasses without useless creation: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static bool DisablePrefix(CompassDriverBricktron __instance, Labor labor)
        {
            if (active == null || !active.Value) return true;
            try
            {
                if (__instance == null || labor == null) return true;
                CompassDispenser d = dispenserOf(__instance);
                if (d == null) return true;
                Dictionary<GameObject, SoloCompass> map = soloMapOf(d);
                if (map == null) return true;
                return map.ContainsKey(labor.gameObject);
            }
            catch { return true; }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
