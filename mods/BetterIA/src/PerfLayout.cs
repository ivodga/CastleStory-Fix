// Castle Story Fix - Better IA : lighter UI layout (Performance)
//
// Every UI element carries a LayoutElementWidgetComponent (≈ 650 in a game). Unity calls its Update and LateUpdate
// every frame, but they only do something if the element is "trimmed" or "clamped to the edge" (_isTrimming,
// _isClamping): otherwise the call is empty, and still costs (≈ 0.6 ms per frame in total).
// Here: the component is disabled as long as it is neither trimmed nor clamped, and enabled again right before it
// becomes so (BeginTrimming, BeginClamping), before the game raises its flag: its OnEnable stays empty at that moment,
// as in the game. Update, LateUpdate and OnEnable do nothing without these flags, and the rest of the component
// (position tracking through signals, Refresh called by the panel) does not depend on "enabled": the result is the
// same.
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.UI.Builder.Widget;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLayoutModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<LayoutElementWidgetComponent, bool> trimming, clamping;
        static readonly HashSet<LayoutElementWidgetComponent> asleep = new HashSet<LayoutElementWidgetComponent>();
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.miseenpage");
            try
            {
                trimming = Fields.Getter<LayoutElementWidgetComponent, bool>("_isTrimming");
                clamping = Fields.Getter<LayoutElementWidgetComponent, bool>("_isClamping");
                var t = typeof(LayoutElementWidgetComponent);
                var wake = new HarmonyMethod(typeof(PerfLayoutModule), "WakePrefix");
                harmony.Patch(Fields.Need(t, "BeginTrimming", Type.EmptyTypes), prefix: wake);
                harmony.Patch(Fields.Need(t, "BeginClamping", Type.EmptyTypes), prefix: wake);
                harmony.Patch(Fields.Need(t, "Refresh", new[] { typeof(Brix.UI.Builder.Menu.IWidget) }),
                    postfix: new HarmonyMethod(typeof(PerfLayoutModule), "SleepPostfix"));
                harmony.Patch(Fields.Need(t, "OnDestroy", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(PerfLayoutModule), "ForgetPostfix"));
                active.SettingChanged += (s, e) => { if (!active.Value) WakeAll(); };
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter UI layout: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // Enabled before the flag is raised (the prefix runs even if the game then does nothing: without a flag, the
        // component is simply put back to sleep at the next Refresh).
        static void WakePrefix(LayoutElementWidgetComponent __instance)
        {
            if (!asleep.Remove(__instance)) return;
            if (__instance != null) __instance.enabled = true;
        }

        static void SleepPostfix(LayoutElementWidgetComponent __instance)
        {
            if (active == null || !active.Value || __instance == null || !__instance.enabled) return;
            if (trimming(__instance) || clamping(__instance)) return;
            __instance.enabled = false;
            asleep.Add(__instance);
        }

        static void ForgetPostfix(LayoutElementWidgetComponent __instance) { asleep.Remove(__instance); }

        static void WakeAll()
        {
            foreach (var c in asleep) if (c != null) c.enabled = true;
            asleep.Clear();
        }

        void OnDestroy()
        {
            try { WakeAll(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
