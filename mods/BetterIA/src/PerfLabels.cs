// Castle Story Fix - Better IA : lighter labels above units (Performance)
//
// Every frame, for each unit or building with a label (name, icon, bubble...), OverheadDisplay.BrixUpdate rewrites
// the label's draw order (Canvas.sortingOrder, from its distance to the camera), even when it does not change, which
// makes the UI re-sort.
// Here: the same computation as the game (same main camera, same distance), but the draw order is only written when
// it changes. The result on screen is the same.
// (The main camera comes from PerfCameraModule.Main(): looked up once per frame when the optimizations are on, at
// each call like the game otherwise; see PerfCamera.cs.)
// Local display: nothing changes in the game or on the network.
using System;
using BepInEx.Configuration;
using Brix.NewUI.OverheadDisplay;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLabelsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<OverheadDisplay, Canvas> mainCanvasOf;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.etiquettes");
            try
            {
                mainCanvasOf = Fields.Getter<OverheadDisplay, Canvas>("MainCanvas");
                harmony.Patch(Fields.Need(typeof(OverheadDisplay), "BrixUpdate", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLabelsModule), "SortPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter unit labels: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // OverheadDisplay.BrixUpdate replayed (the base method it calls, UpdatableGameComponent.BrixUpdate, is empty).
        static bool SortPrefix(OverheadDisplay __instance)
        {
            if (active == null || !active.Value) return true;
            if (!__instance.SortBasedOnCamera) return false;
            Camera main = PerfCameraModule.Main();
            if (main == null) return true; // the game does as before (and reports its error)
            int order = -(int)Mathf.Abs(Vector3.Distance(__instance.pivot.position, main.transform.position));
            Canvas canvas = mainCanvasOf(__instance);
            if (PerfLabelCanvasesModule.SortDeferred(__instance, order)) return false; // label fully removed from drawing: order kept, written when it comes back
            if (canvas.sortingOrder != order) canvas.sortingOrder = order;
            return false;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
