// Castle Story Fix - Better IA: Lua UI panels refreshed less often (Performance)
//
// A single mechanism (a queue of panel.Refresh() requested by Lua, noted once per panel in the order of the
// first request, and the same hooks) serves two cascades:
//
// 1. Workbench menus (CraftingStation.lua_UpdateSelection). Selecting or leaving a workbench starts a Lua cascade
// (Data.Operable:OnSetSelected): the "queue", "content" and "selection" events each refresh their
// buttons, then the window (Menu_Popup._Set) refreshes all its buttons again. Each menu button (ButtonPanel,
// about 7 sub-panels) is thus redrawn 2 to 4 times in the same cascade, with the same final result (measured:
// 2 x 1165 refreshes, about 35 ms per cascade). Here, during ONE cascade, the panel.Refresh() requested by
// Lua are noted and done at the end of that same cascade, still within Picking.Update (or InputModeController.Update):
// nothing else runs between the request and the refresh, and everything that follows in the frame (LateUpdate, position
// tracking, layout, rendering) sees the panels exactly in the game's state. Deselection and selection
// stay two separate cascades: appearing and disappearing (SetActive, "hide the first frame", tracking
// reset) happen as before. Scope limited to the proven cases: cascade to "no workbench" (the whole workbench
// menu is hidden from the start), or from "no workbench" when Lua did see it (old queue and content
// empty: each visibility changes only once). Direct switch from one workbench to another, nested cascade:
// game behaviour. Before any other Lua UI call (opening or closing a menu, adding a panel,
// flags...), the noted refreshes are done.
//
// 2. Tool change (Picking.UpdateOverridePicker: picking or dropping a blueprint, aiming...). When the tool changes,
// Picking.SetPick goes through the OverridePicker setter, which raises hk_OnSetPicker BEFORE storing the new tool; the only
// Lua listener (GameMenu.lua:4056) runs _m.onSetInputMode, whose 8 listeners (GameMenu.lua 971 to 1115: "blueprint"
// buttons of the Build task) only do h.ev_refresh:Invoke(), themselves only listened to by Menu_Popup and
// Menu_Tooltip (p.RefreshAll / p_arrow.Refresh: only panel.Refresh()). Then, in the same cascade and without
// condition (UpdateOverridePicker sets flag = true after any SetPick), hk_OnSetPickerOptions runs exactly the same
// _m.onSetInputMode again (GameMenu.lua:4057): each panel refreshed in the first pass is refreshed again in the second,
// with the final state, at the same moment as in the game. The first refresh therefore only leaves a trace through
// what depends on history (and not on the final values only): making an object appear then disappear (OnEnable /
// OnDisable, Animator reset, "hide the first frame"), automatic size fitting, tracking,
// trimming. Here, during this first pass (window = the OverridePicker setter call made by the SetPick
// of UpdateOverridePicker, i.e. exactly the raising of hk_OnSetPicker), a
// panel.Refresh() is only skipped if the panel is of a checked type (ImagePanel, LabelPanel, StandardButtonPanel,
// HorizontalLayoutPanel, Lua-driven VerticalLayoutPanel), all its elements are of a checked type (layout,
// image, text, button, highlight animation, layout group: each value written only if it
// changes, nothing that depends on previous writes), with no fitting, tracking, trimming or gauge value, AND
// this refresh would not change its visibility (Visible value read now, at the exact moment the game would
// read it, compared with the object's active state). Otherwise, or as soon as Lua does anything other than a panel.Refresh() on
// the UI, the skipped refreshes are done right away and the rest of the pass goes as in the game.
// After the window, each skipped panel must be refreshed again in the cascade; if it was not at the end
// of UpdateOverridePicker (unplanned case: listener unplugged, error), it is at that moment (catch-up, counted).
//
// Both covered by the "Optimizations" setting; off: the hooks let everything through, exact original game.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Brix.Components;
using Brix.Game.Components;
using Brix.Input;
using Brix.UI.Builder.Lui;
using Brix.UI.Builder.Menu;
using Brix.UI.Builder.Panel;
using Brix.UI.Builder.Widget;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfPanelsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;        // workbenches
        static ConfigEntry<bool> activeTools;  // tool change
        static PerfPanelsModule inst;
        Harmony harmony, harmonyTools;

        // grouping window
        static bool deferring;      // a grouped workbench cascade is in progress
        static bool flushing;       // noted refreshes being done
        static int depth;    // nested lua_UpdateSelection calls

        struct Request { public IPanel p; public Table t; }
        static readonly List<Request> queue = new List<Request>(1024);
        static readonly HashSet<IPanel> noted = new HashSet<IPanel>(new RefEq());

        // last state seen by Lua (Data.Operable._getSelected)
        static bool known;          // the previous call was listened to by Lua
        static bool previousEmpty;  // and it was "no workbench"

        // access to the Lua hook CraftingStation.hk_OnSetSelected (subscriber count)
        static object hook;
        static FieldInfo signalField;
        static PropertyInfo countProp;

        // tool change
        static bool skipping;          // window open: first pass of hk_OnSetPicker
        static int toolCascade;    // nested UpdateOverridePicker calls
        static int setPickDepth;     // nested SetPick calls
        static bool windowDone;   // this cascade's SetPick already happened
        static bool inSetPick;    // inside the SetPick done by UpdateOverridePicker
        static readonly List<Request> pending = new List<Request>(256);       // skipped, to refresh again
        static readonly HashSet<IPanel> pendingSet = new HashSet<IPanel>(new RefEq());
        static int nWindows, nSkipped, nForced, nCaughtUp, nLog;

        sealed class RefEq : IEqualityComparer<IPanel>
        {
            public bool Equals(IPanel a, IPanel b) { return ReferenceEquals(a, b); }
            public int GetHashCode(IPanel o) { return RuntimeHelpers.GetHashCode(o); }
        }

        void Awake()
        {
            inst = this;
            active = ModSettings.Perf;
            activeTools = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.panneaux");
            bool baseOk = false;
            try
            {
                try
                {
                    hook = AccessTools.Field(typeof(CraftingStation), "lua_OnSetSelected").GetValue(null);
                    signalField = AccessTools.Field(hook.GetType(), "_signal");
                    object sig = signalField.GetValue(hook);
                    countProp = AccessTools.Property(sig.GetType(), "ConnectionCount");
                    if (countProp == null) throw new Exception("ConnectionCount not found");
                }
                catch (Exception e)
                {
                    hook = null;
                    BetterIAPlugin.Log.LogInfo("Workbench menus: Lua subscribers unreadable, only deselection is grouped (" + e.Message + ")");
                }

                // every Lua UI call other than panel.Refresh(): what is noted is done first
                MethodInfo before = AccessTools.Method(typeof(PerfPanelsModule), "OtherPrefix");
                Type[] lui = { typeof(IsMenuLuiExtensions), typeof(HasPanelsLuiExtensions), typeof(HasMenusLuiLuiExtensions),
                               typeof(HasWidgetsLuiExtensions), typeof(HasFlagsLuiExtensions), typeof(HasConnectionsLuiExtensions),
                               typeof(ScanLuiExtension) };
                foreach (Type t in lui)
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    {
                        if (m.ReturnType != typeof(DynValue)) continue;
                        bool ctx = false;
                        foreach (ParameterInfo pi in m.GetParameters()) if (pi.ParameterType == typeof(ScriptExecutionContext)) ctx = true;
                        if (ctx) harmony.Patch(m, prefix: new HarmonyMethod(before));
                    }

                harmony.Patch(Fields.Need(typeof(IsPanelLuiExtensions), "Refresh"),
                    prefix: new HarmonyMethod(typeof(PerfPanelsModule), "RefreshPrefix"));
                // last: the window only opens if everything else is in place
                harmony.Patch(Fields.Need(typeof(CraftingStation), "lua_UpdateSelection", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfPanelsModule), "SelectionPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfPanelsModule), "SelectionFinalizer"));
                baseOk = true;
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                deferring = false;
                BetterIAPlugin.Log.LogWarning("Workbench menus refreshed once per selection: not hooked, game behaviour (" + e.Message + ")");
            }

            // tool change: only if the shared hooks are in place
            if (!baseOk) return;
            harmonyTools = new Harmony("castlestoryfix.betteria.perf.panneaux.outils");
            try
            {
                if (fRect == null) throw new Exception("LayoutElementWidgetComponent._rectTransform not found");
                harmonyTools.Patch(Fields.Need(typeof(Picking), "UpdateOverridePicker", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfPanelsModule), "CascadePrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfPanelsModule), "CascadeFinalizer"));
                harmonyTools.Patch(Fields.Need(typeof(Picking), "SetPick"),
                    prefix: new HarmonyMethod(typeof(PerfPanelsModule), "SetPickPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfPanelsModule), "SetPickFinalizer"));
                // last: the window only opens if the end of cascade (catch-up) is in place
                MethodInfo setter = AccessTools.PropertySetter(typeof(Picking), "OverridePicker");
                if (setter == null) throw new Exception("Picking.OverridePicker not found");
                harmonyTools.Patch(setter,
                    prefix: new HarmonyMethod(typeof(PerfPanelsModule), "SetterPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfPanelsModule), "SetterFinalizer"));
            }
            catch (Exception e)
            {
                try { harmonyTools.UnpatchSelf(); } catch { }
                skipping = false;
                BetterIAPlugin.Log.LogWarning("Task buttons refreshed once per tool change: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // 1: Lua listens; 0: nobody (game menu closed); -1: unknown
        static int Listening()
        {
            try
            {
                if (hook == null) return -1;
                object sig = signalField.GetValue(hook);
                if (sig == null) return 0;
                return (int)countProp.GetValue(sig, null) != 0 ? 1 : 0;
            }
            catch { return -1; }
        }

        // CraftingStation.lua_UpdateSelection: start of a cascade
        static void SelectionPrefix(out bool __state)
        {
            __state = deferring;
            depth++;
            try
            {
                if (skipping) EndSkip(); // tool window open: game behaviour from here on
                Flush(); // nested cascade: what was noted is done now, as in the game
                bool ok = false;
                CraftingStation cur = UIGameObserver.crafting != null ? UIGameObserver.crafting.CurrentSelected : null;
                bool curEmpty = ((IBrixComponent)(object)cur).IsNullOrReleased(); // same test as CraftingStation.GetSelected on the Lua side
                int listening = Listening();
                if (listening == 1)
                {
                    ok = curEmpty || (known && previousEmpty);
                    known = true;
                    previousEmpty = curEmpty;
                }
                else
                {
                    ok = curEmpty && listening == -1;
                    known = false;
                }
                deferring = ok && depth == 1 && active != null && active.Value;
            }
            catch { deferring = false; }
        }

        static Exception SelectionFinalizer(Exception __exception, bool __state)
        {
            try { Flush(); } catch { }
            deferring = __state;
            if (depth > 0) depth--;
            return __exception;
        }

        // IsPanelLuiExtensions.Refresh: panel.Refresh() called from Lua
        static bool RefreshPrefix(IIsPanelLui _this, ref DynValue __result)
        {
            if (flushing) return true;
            if (deferring)
            {
                try
                {
                    Table t = _this.T;
                    if (!LuiBuilder.MapHelper.HasPanel(t)) return true;
                    IPanel p = LuiBuilder.MapHelper.GetPanel(t);
                    if (p == null || !p.HasInstance) return true; // the game does nothing (or fails): let it do so
                    if (noted.Add(p)) queue.Add(new Request { p = p, t = t });
                    __result = DynValue.Void;
                    return false;
                }
                catch { return true; }
            }
            if (skipping) return SkipPrefix(_this, ref __result);
            if (pendingSet.Count != 0)
            {
                // normal refresh after the window: the skipped panel gets its real refresh
                try
                {
                    Table t = _this.T;
                    if (LuiBuilder.MapHelper.HasPanel(t)) pendingSet.Remove(LuiBuilder.MapHelper.GetPanel(t));
                }
                catch { }
            }
            return true;
        }

        static void OtherPrefix()
        {
            if (flushing) return;
            if (skipping) { try { EndSkip(); } catch { skipping = false; } return; }
            if (!deferring || queue.Count == 0) return;
            try { Flush(); } catch { }
        }

        // Does the noted refreshes, in the order of the first requests. A request made meanwhile
        // (a refresh that triggers another) goes through right away, as in the game.
        static void Flush()
        {
            if (flushing || queue.Count == 0) return;
            flushing = true;
            try
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    Request d = queue[i];
                    try
                    {
                        // checked again: panel removed or released between the request and now
                        if (!LuiBuilder.MapHelper.HasPanel(d.t) || !ReferenceEquals(LuiBuilder.MapHelper.GetPanel(d.t), d.p)) continue;
                        d.p.QueueRefresh(); // game path: HasInstance then Refresh
                    }
                    catch (Exception e)
                    {
                        BetterIAPlugin.Log.LogWarning("Panels: refresh failed (" + e.Message + ")");
                    }
                }
            }
            finally
            {
                queue.Clear();
                noted.Clear();
                flushing = false;
            }
        }

        // ---------- tool change ----------

        // Picking.UpdateOverridePicker
        static void CascadePrefix()
        {
            toolCascade++;
            if (toolCascade == 1) { windowDone = false; inSetPick = false; }
        }

        static Exception CascadeFinalizer(Exception __exception)
        {
            if (toolCascade > 0) toolCascade--;
            if (toolCascade == 0)
            {
                try { if (skipping) EndSkip(); } catch { skipping = false; }
                try { CatchUp(); } catch { pending.Clear(); pendingSet.Clear(); }
            }
            return __exception;
        }

        // Picking.SetPick: only the first call of a cascade, made by UpdateOverridePicker itself (not nested),
        // can open the window; a SetPick requested afterwards by Lua (Picking.SetBlueprintPicker) does not open it.
        static void SetPickPrefix(out bool __state)
        {
            setPickDepth++;
            __state = toolCascade == 1 && setPickDepth == 1 && !windowDone;
            if (__state) inSetPick = true;
        }

        static Exception SetPickFinalizer(Exception __exception, bool __state)
        {
            if (setPickDepth > 0) setPickDepth--;
            if (__state) { inSetPick = false; windowDone = true; }
            return __exception;
        }

        // Picking.set_OverridePicker called by this SetPick: the window covers exactly hk_OnSetPicker
        static void SetterPrefix(Picking __instance, Picker value, out bool __state)
        {
            __state = false;
            try
            {
                if (inSetPick && setPickDepth == 1 && !skipping && !deferring && !flushing && activeTools != null && activeTools.Value
                    && __instance.OverridePicker != value) // same test as the setter: otherwise hk_OnSetPicker is not raised
                {
                    skipping = true;
                    __state = true;
                    nWindows++;
                }
            }
            catch { skipping = false; __state = false; }
        }

        static Exception SetterFinalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                try
                {
                    if (!skipping) { /* already back to the game behaviour */ }
                    else if (__exception != null) EndSkip(); // no second pass: done right away
                    else
                    {
                        // end of the window: the skipped ones wait for their real refresh (hk_OnSetPickerOptions)
                        skipping = false;
                        for (int i = 0; i < queue.Count; i++)
                            if (pendingSet.Add(queue[i].p)) pending.Add(queue[i]);
                        queue.Clear();
                        noted.Clear();
                    }
                }
                catch { skipping = false; try { Flush(); } catch { } }
                LogStats();
            }
            return __exception;
        }

        // First pass: skips a safe panel.Refresh(), otherwise goes back to the game behaviour.
        static bool SkipPrefix(IIsPanelLui _this, ref DynValue __result)
        {
            try
            {
                Table t = _this.T;
                if (!LuiBuilder.MapHelper.HasPanel(t)) return true;
                IPanel p = LuiBuilder.MapHelper.GetPanel(t);
                if (p == null || !p.HasInstance) return true; // the game does nothing
                if (!noted.Contains(p))
                {
                    if (!IsSafe(p))
                    {
                        nForced++;
                        EndSkip(); // the skipped ones first (game order), then this one and the rest normally
                        return true;
                    }
                    noted.Add(p);
                    queue.Add(new Request { p = p, t = t });
                }
                nSkipped++;
                __result = DynValue.Void;
                return false;
            }
            catch
            {
                try { EndSkip(); } catch { skipping = false; }
                return true;
            }
        }

        // Window closed before the end: what was skipped is refreshed now, the rest goes as in the game.
        static void EndSkip()
        {
            skipping = false;
            Flush();
        }

        // End of cascade: a skipped panel that did not get its second refresh gets it now.
        static void CatchUp()
        {
            if (pending.Count == 0) { pendingSet.Clear(); return; }
            flushing = true;
            try
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    Request d = pending[i];
                    if (!pendingSet.Contains(d.p)) continue;
                    try
                    {
                        if (!LuiBuilder.MapHelper.HasPanel(d.t) || !ReferenceEquals(LuiBuilder.MapHelper.GetPanel(d.t), d.p)) continue;
                        nCaughtUp++;
                        d.p.QueueRefresh();
                    }
                    catch (Exception e)
                    {
                        BetterIAPlugin.Log.LogWarning("Task buttons: catch-up failed (" + e.Message + ")");
                    }
                }
            }
            finally
            {
                pending.Clear();
                pendingSet.Clear();
                flushing = false;
            }
        }

        static void LogStats()
        {
            if (nLog < 3 || nWindows % 500 == 0)
            {
                nLog++;
                BetterIAPlugin.Log.LogInfo("Task buttons, tool change: " + nWindows + " change(s), " + nSkipped +
                    " duplicate refresh(es) avoided, " + nForced + " done like the game (visibility changing or panel not checked), " +
                    nCaughtUp + " catch-up(s)");
            }
        }

        // ---------- checking a panel ----------

        static readonly FieldInfo fRect = AccessTools.Field(typeof(LayoutElementWidgetComponent), "_rectTransform");

        static readonly HashSet<Type> panelTypes = new HashSet<Type> {
            typeof(ImagePanel), typeof(LabelPanel), typeof(StandardButtonPanel), typeof(HorizontalLayoutPanel), typeof(VerticalLayoutPanel) };
        static readonly HashSet<Type> elementTypes = new HashSet<Type> {
            typeof(LayoutElementWidgetComponent), typeof(LabelLayoutElementWidgetComponent), typeof(ImageWidgetComponent),
            typeof(LabelWidgetComponent), typeof(ButtonWidgetComponent), typeof(FrameAnimatorWidgetComponent),
            typeof(HorizontalLayoutGroupWidgetComponent), typeof(VerticalLayoutGroupWidgetComponent) };

        sealed class TypeInfo { public MethodInfo comp; public PropertyInfo widgets; public Array ids; }
        sealed class PanelInfo { public object inst; public bool safe; public IWidget[] all; public IWidget wLayout; public RectTransform rt; }
        static readonly Dictionary<Type, TypeInfo> byType = new Dictionary<Type, TypeInfo>();
        static readonly Dictionary<IPanel, PanelInfo> infos = new Dictionary<IPanel, PanelInfo>(new RefEq());

        // True if skipping this refresh leaves no trace: panel and elements of a checked type, with no value
        // that depends on history, and a visibility that would not change (read now, as the game would read it).
        static bool IsSafe(IPanel p)
        {
            BasePanel bp = p as BasePanel;
            if (bp == null) return false;
            PanelInfo inf;
            if (!infos.TryGetValue(p, out inf) || !ReferenceEquals(inf.inst, bp.BaseInstance) || !SameElements(p, inf))
            {
                inf = Build(p, bp);
                if (infos.Count > 4096) infos.Clear();
                infos[p] = inf;
            }
            if (!inf.safe) return false;
            if (inf.rt == null) return true; // no layout element: nothing turns on or off
            // same read as LayoutElementWidgetComponent.Refresh
            bool visible = true;
            if (inf.wLayout != null && inf.wLayout.Is<IGetVisible>()) visible = (inf.wLayout as IGetVisible).GetVisible();
            return inf.rt.gameObject.activeSelf == visible;
        }

        static bool SameElements(IPanel p, PanelInfo inf)
        {
            Dictionary<string, IWidget> d = p.LuaWidget;
            if (d == null) return false;
            foreach (KeyValuePair<string, IWidget> kv in d)
                if (Array.IndexOf(inf.all, kv.Value) < 0) return false;
            return true;
        }

        static PanelInfo Build(IPanel p, BasePanel bp)
        {
            PanelInfo inf = new PanelInfo { inst = bp.BaseInstance, safe = false, all = new IWidget[0] };
            try
            {
                Type pt = p.GetType();
                if (!panelTypes.Contains(pt) || !bp.LuaDriven || bp.IgnoresWidgets || bp.BaseInstance == null) return inf;
                TypeInfo ti;
                if (!byType.TryGetValue(pt, out ti))
                {
                    ti = null;
                    foreach (Type it in pt.GetInterfaces())
                        if (it.IsGenericType && it.GetGenericTypeDefinition() == typeof(IPanel<>))
                        {
                            ti = new TypeInfo { comp = it.GetMethod("GetWidgetComponent"), widgets = it.GetProperty("Widget"),
                                                ids = Enum.GetValues(it.GetGenericArguments()[0]) };
                            break;
                        }
                    byType[pt] = ti;
                }
                if (ti == null || ti.comp == null || ti.widgets == null) return inf;
                IDictionary dict = ti.widgets.GetValue(p, null) as IDictionary;
                if (dict == null) return inf;
                List<IWidget> all = new List<IWidget>();
                int layouts = 0;
                foreach (object id in ti.ids)
                {
                    IWidget w = dict.Contains(id) ? dict[id] as IWidget : null;
                    if (w != null)
                    {
                        if (!(w is LuaWidget) || Risky(w)) return inf;
                        all.Add(w);
                    }
                    object c = ti.comp.Invoke(p, new object[] { id });
                    if (c == null) continue;
                    UnityEngine.Object uc = c as UnityEngine.Object;
                    if (uc == null || !elementTypes.Contains(c.GetType())) return inf; // destroyed or unchecked type
                    // size constraints computed on the text of the previous refresh: the order matters
                    if (w != null && c is LabelLayoutElementWidgetComponent
                        && (w.Is<IGetAutoMinWidth>() || w.Is<IGetAutoMinHeight>() || w.Is<IGetAutoPreferredWidth>() || w.Is<IGetAutoPreferredHeight>())) return inf;
                    if (w != null && c is LabelWidgetComponent && w.Is<IGetAutoPreferredHeight>() && w.Is<IGetLineSpacing>()) return inf;
                    LayoutElementWidgetComponent le = c as LayoutElementWidgetComponent;
                    if (le != null)
                    {
                        if (++layouts > 1) return inf;
                        inf.rt = fRect.GetValue(le) as RectTransform;
                        if (inf.rt == null) return inf;
                        inf.wLayout = w;
                    }
                }
                inf.all = all.ToArray();
                inf.safe = true;
            }
            catch { inf.safe = false; }
            return inf;
        }

        // values whose effect depends on the previous refreshes
        static bool Risky(IWidget w)
        {
            return w.Is<IGetAutoFit>() || w.Is<IGetAutoFitPlus>() || w.Is<IGetAutoFitOnce>() || w.Is<IGetAutoFitForcesLayoutUpdate>()
                || w.Is<IGetAutoFitHorizontal>() || w.Is<IGetAutoFitVertical>()
                || w.Is<IGetAnchoredPositionTracking>() || w.Is<IGetOrientationTracking>()
                || w.Is<IGetAnchoredPositionTrimming>() || w.Is<IGetAnchoredPositionClamping>()
                || w.Is<IGetHpTracking>() || w.Is<IGetStaminaTracking>() || w.Is<IGetCaptureTracking>()
                || w.Is<IGetFill>() || w.Is<IGetTrimsChildren>() || w.Is<IGetClampsChildren>();
        }

        void OnDestroy()
        {
            try { Flush(); } catch { }
            deferring = false;
            skipping = false;
            try { CatchUp(); } catch { }
            try { if (harmonyTools != null) harmonyTools.UnpatchSelf(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            if (inst == this) inst = null;
        }
    }
}
