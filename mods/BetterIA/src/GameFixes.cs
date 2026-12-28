// Castle Story Fix - Better IA : fixes for game bugs that cost performance.
//  - Info above units: "drivers" of destroyed units stay subscribed to the key that shows this info. At each press,
//    each of them crashes (exception + long report in the log). The destroyed driver is ignored and unsubscribed.
//    1.40.1: the key has TWO handlers (pressed and released). Only the "pressed" one was handled and unsubscribed: the
//    "released" one of every destroyed driver stayed subscribed and crashed at each release of the key, in
//    OverheadDisplay.Show (log: Rewired "Player input event callback", ShowOverHeadsButtonUp; seen after leaving a game,
//    the drivers of the previous game). Both handlers are now guarded, and both are unsubscribed at the first call.
//    1.40.2: no need to wait for a key press any more: every driver that subscribes (TemplateConnectToSignals) is noted,
//    and one that has properly unsubscribed (TemplateDisconnectFromSignals with the input system ready) is forgotten.
//    At each scene change, the destroyed drivers still noted are unsubscribed from both handlers. A destroyed driver
//    still subscribed is held by the input system (alive for the whole session), and with it everything it references
//    (its unit's components): memory of the previous game kept. The log gives their number at each scene change.
//  - Assignment icon of a unit (Labor.GetAssignationIcon): a unit with no post and no task (or whose task has no
//    beacon), for example during a transition, while loading or on a client, made the display above it crash at each
//    refresh (tens of thousands of exceptions possible). No icon in that case.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class GameFixesModule : MonoBehaviour
    {
        Harmony harmony;
        static MethodInfo handler, handlerUp;
        static FieldInfo displayField;

        void Awake()
        {
            try
            {
                harmony = new Harmony("castlestoryfix.betteria.correctifs");
                handler = AccessTools.Method(typeof(OverheadDisplayDriver), "ShowOverHeadsButtonDown");
                handlerUp = AccessTools.Method(typeof(OverheadDisplayDriver), "ShowOverHeadsButtonUp");
                displayField = AccessTools.Field(typeof(OverheadDisplayDriver), "overheadDisplay");
                if (handler != null) harmony.Patch(handler, prefix: new HarmonyMethod(typeof(GameFixesModule), "OverheadPrefix"));
                if (handlerUp != null) harmony.Patch(handlerUp, prefix: new HarmonyMethod(typeof(GameFixesModule), "OverheadPrefix"));
                MethodInfo connect = AccessTools.Method(typeof(OverheadDisplayDriver), "TemplateConnectToSignals");
                MethodInfo disconnect = AccessTools.Method(typeof(OverheadDisplayDriver), "TemplateDisconnectFromSignals");
                if (connect != null && disconnect != null && handler != null && handlerUp != null)
                {
                    harmony.Patch(connect, postfix: new HarmonyMethod(typeof(GameFixesModule), "ConnectPostfix"));
                    harmony.Patch(disconnect, postfix: new HarmonyMethod(typeof(GameFixesModule), "DisconnectPostfix"));
                    UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
                    UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
                }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Fix for info above units: inactive (" + e.Message + ")"); }
            try
            {
                harmony.Patch(AccessTools.Method(typeof(Brix.Game.AI.Labor), "GetAssignationIcon"), prefix: new HarmonyMethod(typeof(GameFixesModule), "AssignIconPrefix"));
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Fix for the assignment icon: inactive (" + e.Message + ")"); }
        }

        static int dropped;
        // drivers subscribed to the key and not (properly) unsubscribed yet; reference equality, no native call
        static readonly HashSet<OverheadDisplayDriver> subscribed = new HashSet<OverheadDisplayDriver>(SameRef<OverheadDisplayDriver>.Instance);
        static readonly List<OverheadDisplayDriver> purge = new List<OverheadDisplayDriver>();

        static void ConnectPostfix(OverheadDisplayDriver __instance) { if ((object)__instance != null) subscribed.Add(__instance); }

        // the game only unsubscribes when its input system is ready: otherwise the driver stays noted
        static void DisconnectPostfix(OverheadDisplayDriver __instance)
        {
            bool ready = false;
            try { ready = Rewired.ReInput.isReady; } catch { }
            if (ready) subscribed.Remove(__instance);
        }

        // new scene (menu or game): the destroyed drivers still noted are unsubscribed from both handlers
        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            try
            {
                if (subscribed.Count == 0) return;
                purge.Clear();
                foreach (OverheadDisplayDriver d in subscribed) if (d == null) purge.Add(d); // Unity null: destroyed
                if (purge.Count == 0) return;
                Rewired.Player p = null;
                try { if (Rewired.ReInput.isReady) p = Brix.Input.PickingUtility.Player; } catch { }
                if (p == null) return; // input system not ready: next scene change
                string first = TypeName(purge[0]);
                foreach (OverheadDisplayDriver d in purge)
                {
                    Unsubscribe(p, d, handler);
                    Unsubscribe(p, d, handlerUp);
                    subscribed.Remove(d);
                }
                BetterIAPlugin.Log.LogInfo("Info above units: scene change, " + purge.Count + " destroyed driver(s) were still subscribed to the key, unsubscribed (first: " + first + "); " + subscribed.Count + " alive");
                purge.Clear();
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Info above units: cleanup at scene change (" + e.Message + ")"); }
        }

        static bool OverheadPrefix(OverheadDisplayDriver __instance)
        {
            try
            {
                UnityEngine.Object disp = displayField != null ? displayField.GetValue((object)__instance) as UnityEngine.Object : null;
                if (__instance != null && (displayField == null || disp != null)) return true;
                // driver (or its display) destroyed: unsubscribe it from the key, without exception
                // both handlers (pressed, released), so that the other one does not crash later; removing one that is
                // already gone does nothing
                Rewired.Player p = null;
                try { p = Brix.Input.PickingUtility.Player; } catch { }
                if (p != null)
                {
                    Unsubscribe(p, __instance, handler);
                    Unsubscribe(p, __instance, handlerUp);
                    subscribed.Remove(__instance);
                }
                if (++dropped == 1 || dropped % 100 == 0) BetterIAPlugin.Log.LogInfo("Info above units: " + dropped + " vanished unit(s) unsubscribed from the key (pressed and released)" + (dropped == 1 ? " (first: " + TypeName(__instance) + ")" : ""));
                return false;
            }
            catch { return true; }
        }

        static void Unsubscribe(Rewired.Player p, OverheadDisplayDriver d, MethodInfo m)
        {
            if (m == null) return;
            try { p.RemoveInputEventDelegate((Action<Rewired.InputActionEventData>)Delegate.CreateDelegate(typeof(Action<Rewired.InputActionEventData>), (object)d, m)); }
            catch { }
        }

        // the C# object of a destroyed driver still knows its type
        static string TypeName(object o) { try { return o != null ? o.GetType().Name : "?"; } catch { return "?"; } }

        static int noIcon;

        // Same path as the game, without the crash: post -> its icon; otherwise task -> beacon -> icon.
        static bool AssignIconPrefix(Brix.Game.AI.Labor __instance, ref Sprite __result)
        {
            try
            {
                var op = __instance.Operable;
                if (op != null)
                {
                    var key = op.Icon;
                    if (key != null) return true; // normal case: the game handles it
                }
                else
                {
                    var pr = __instance.Project;
                    if (pr != null && pr.Balise != null && pr.Balise.Meta != null) return true; // normal case
                }
                __result = null;
                if (++noIcon == 1 || noIcon % 1000 == 0) BetterIAPlugin.Log.LogInfo("Assignment icon: " + noIcon + " display(s) without post or task avoided (game crash)");
                return false;
            }
            catch { return true; }
        }

        void OnDestroy()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            if (harmony != null) harmony.UnpatchSelf();
        }
    }
}
