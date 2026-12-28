// Castle Story Fix - Better IA : useless visibility computation removed (Performance)
//
// Every frame, for each living unit (visible or not), ScreenSignaler.BrixUpdate recomputes whether one of its
// pieces is in the camera's view (6 camera planes, then each piece of the unit, hidden accessories included), only
// to fill the "Visible" field. That field is read nowhere (not by the game, the Lua or the mods): the "enters the
// screen / leaves the screen" signals come from BrixSlowUpdate, which redoes its whole computation itself and stays
// untouched.
// Here: this per-frame computation is skipped. No effect on the game or the network.
using System;
using BepInEx.Configuration;
using Brix.Game;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfVisibilityModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.visibilite");
            try
            {
                harmony.Patch(Fields.Need(typeof(ScreenSignaler), "BrixUpdate", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfVisibilityModule), "UpdatePrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Useless visibility computation removed: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static bool UpdatePrefix()
        {
            return active == null || !active.Value;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
