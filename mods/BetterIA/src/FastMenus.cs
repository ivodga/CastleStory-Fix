// Castle Story Fix - Menus built only once (part of the Better IA mod)
//
// When the game opens a menu, it creates all its elements, then opens its sub-menus, and each one recreates its own
// elements: those the parent menu had just created are destroyed and remade (measured when loading a game:
// 20,655 creations for 6,724 elements, i.e. each element created 3 times, ~7 s out of 12.8 s for a single menu).
// Here: while a menu (and its sub-menus) is opening, an element already created during this same opening is
// not destroyed and recreated; the sub-menu takes it as is, then places it, resets it and fills it as
// usual. An older element (previous opening) is remade as before.
//
// Same cause for placing and filling: the game files each element of a menu both in the menu's list
// and in its parent element, then walks everything from each entry of the list. An element nested twice
// is therefore placed 3 times (first at the menu root, then in its real parent) and filled up to 3 times, with
// the menu's Lua functions at each filling (98,212 Lua calls for a single menu when loading a game).
// Here: a single walk, from the top elements. Each element is placed once, in its final parent, and
// filled once, in the same order as the game's last pass (parent then children). An element whose parent
// is hidden stays filled, as the game did. Also applies in a game, at every menu refresh.
// Covered by the "Optimizations" setting (can be turned off if a menu displays badly).
//
// 1.41.2: a kept element starts again with the geometry of a NEW one. The game destroys the old element and makes a
// copy of its template (BasePanel.Request: Release then Factory.Instantiate), so the sub-menu always got an element
// with the template's size. Kept as is, it carried the size it had been given in its previous place: in the game's
// bottom window (Menu_Popup.lua "TooltipMenu.lyt", fitted to the SUM of its children's widths by
// ContentSizeFitterPlus), the crystal's "Population" and "Energy" sections came in at 990 and 790 px instead of 0 (log
// of 30 December 2026, Military Plus panel trace), the window took 1844 px, then gave the excess to the "Next
// Bricktron" bar, its only flexible part, for the whole game (setting off: 0 px, then 368 px, the right size). Now the
// kept element's RectTransform gets the template's anchors, pivot, size and scale, position zero and no rotation,
// like the copy the game would have made; nothing else changes (same element, same children, filled as before).
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Brix.UI.Builder.Menu;
using Brix.UI.Builder.Panel;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class FastMenusModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static int depth;
        static readonly HashSet<BasePanel> made = new HashSet<BasePanel>();
        static int skipped, created, passes, reset;
        static float nextLog;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.menusrapides");
            int ok = 0;
            try
            {
                var pre = new HarmonyMethod(typeof(FastMenusModule), "PassPrefix");
                var fin = new HarmonyMethod(typeof(FastMenusModule), "PassFinalizer");
                MethodInfo open = AccessTools.Method(typeof(BaseMenu), "Open", Type.EmptyTypes);
                if (open == null) throw new Exception("BaseMenu.Open not found");
                MethodInfo request = AccessTools.Method(typeof(BasePanel), "Request", new[] { typeof(bool) });
                if (request == null) throw new Exception("BasePanel.Request not found");
                harmony.Patch(open, prefix: pre, finalizer: fin);
                foreach (MethodInfo m in typeof(LuaMenu).GetMethods(BindingFlags.Static | BindingFlags.Public))
                    if (m.Name == "LoadMenuTable") harmony.Patch(m, prefix: pre, finalizer: fin);
                harmony.Patch(request, prefix: new HarmonyMethod(typeof(FastMenusModule), "RequestPrefix"), postfix: new HarmonyMethod(typeof(FastMenusModule), "RequestPostfix"));
                ok = 1;
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                depth = 0; made.Clear();
                BetterIAPlugin.Log.LogWarning("Menus built only once: not hooked, game behaviour (" + e.Message + ")");
            }
            // placing and filling in a single walk: hooked separately, no effect on the rest if it fails
            int walk = 0;
            if (ok == 1)
            {
                try
                {
                    MethodInfo parentTree = AccessTools.Method(typeof(BuilderUtility), "ParentTree", new[] { typeof(IMenu), typeof(List<IMenu>) });
                    MethodInfo refreshTree = AccessTools.Method(typeof(BuilderUtility), "RefreshTree", new[] { typeof(IMenu), typeof(bool) });
                    MethodInfo parentRec = AccessTools.Method(typeof(BuilderUtility), "ParentRecursive", new[] { typeof(IPanel), typeof(ILayoutPanel), typeof(List<IMenu>) });
                    MethodInfo refreshOne = AccessTools.Method(typeof(BuilderUtility), "Refresh", new[] { typeof(IRefresh) });
                    if (parentTree == null || refreshTree == null || parentRec == null || refreshOne == null) throw new Exception("BuilderUtility method not found");
                    doParent = (ParentRec)Delegate.CreateDelegate(typeof(ParentRec), parentRec);
                    doRefresh = (RefreshOne)Delegate.CreateDelegate(typeof(RefreshOne), refreshOne);
                    walkHarmony = new Harmony("castlestoryfix.betteria.menusrapides.parcours");
                    walkHarmony.Patch(parentTree, prefix: new HarmonyMethod(typeof(FastMenusModule), "ParentTreePrefix"));
                    walkHarmony.Patch(refreshTree, prefix: new HarmonyMethod(typeof(FastMenusModule), "RefreshTreePrefix"));
                    walk = 1;
                }
                catch (Exception e)
                {
                    try { if (walkHarmony != null) walkHarmony.UnpatchSelf(); } catch { }
                    BetterIAPlugin.Log.LogWarning("Menus built only once: single walk not hooked, game behaviour (" + e.Message + ")");
                }
            }
            if (ok == 1) BetterIAPlugin.Log.LogInfo("Menus built only once: ready" + (walk == 1 ? "" : " (creation only)"));
        }

        // ---- a single walk to place and fill ---------------------------------------------------------------------

        delegate void ParentRec(IPanel child, ILayoutPanel parent, List<IMenu> excludedMenus);
        delegate bool RefreshOne(IRefresh child);
        static ParentRec doParent;
        static RefreshOne doRefresh;
        Harmony walkHarmony;

        sealed class ByRef : IEqualityComparer<IPanel>
        {
            public bool Equals(IPanel a, IPanel b) { return ReferenceEquals(a, b); }
            public int GetHashCode(IPanel p) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p); }
        }
        static readonly ByRef byRef = new ByRef();

        // Reused work lists (a refresh may trigger another one: one per level).
        sealed class Work
        {
            public readonly List<IPanel> tops = new List<IPanel>();
            public readonly HashSet<IPanel> own = new HashSet<IPanel>(byRef);
            public readonly HashSet<IPanel> below = new HashSet<IPanel>(byRef);
        }
        static readonly Stack<Work> pool = new Stack<Work>();
        static Work Take() { return pool.Count > 0 ? pool.Pop() : new Work(); }
        static void Give(Work w) { w.tops.Clear(); w.own.Clear(); w.below.Clear(); if (pool.Count < 8) pool.Push(w); }

        // Top elements of a menu: those of its list that are inside no other element of the list.
        // False if there is nothing to gain (no nested element) or if the list is unexpected: the game then does as before.
        static bool Tops(IMenu menu, Work w)
        {
            List<IPanel> panels = menu.GetPanels();
            if (panels == null || panels.Count < 2) return false;
            for (int i = 0; i < panels.Count; i++)
            {
                IPanel p = panels[i];
                if (p == null) return false;
                w.own.Add(p);
            }
            for (int i = 0; i < panels.Count; i++)
                if (!w.below.Contains(panels[i])) MarkBelow(panels[i], w.below, 0);
            for (int i = 0; i < panels.Count; i++)
                if (!w.below.Contains(panels[i])) w.tops.Add(panels[i]);
            return w.tops.Count > 0 && w.tops.Count < panels.Count;
        }

        static void MarkBelow(IPanel p, HashSet<IPanel> below, int level)
        {
            ILayoutPanel lp = p as ILayoutPanel;
            if (lp == null) return;
            if (level > 200) throw new Exception("menu too deep");
            List<IPanel> kids = lp.GetPanels();
            if (kids == null) return;
            for (int i = 0; i < kids.Count; i++)
            {
                IPanel c = kids[i];
                if (c != null && below.Add(c)) MarkBelow(c, below, level + 1);
            }
        }

        static bool ParentTreePrefix(IMenu menu, List<IMenu> excludedMenus)
        {
            Work w = null;
            try
            {
                if (excludedMenus != null || menu == null || active == null || !active.Value) return true;
                w = Take();
                if (!Tops(menu, w)) { Give(w); return true; }
            }
            catch { if (w != null) Give(w); return true; }
            try
            {
                for (int i = 0; i < w.tops.Count; i++) doParent(w.tops[i], null, null);
            }
            finally { Give(w); }
            return false;
        }

        static bool RefreshTreePrefix(IMenu menu, bool all)
        {
            Work w = null;
            try
            {
                if (!all || menu == null || active == null || !active.Value) return true;
                w = Take();
                if (!Tops(menu, w)) { Give(w); return true; }
            }
            catch { if (w != null) Give(w); return true; }
            try
            {
                for (int i = 0; i < w.tops.Count; i++) RefreshWalk(w.tops[i], true, w.own);
            }
            finally { Give(w); }
            return false;
        }

        // Like the game: a hidden element stops the walk of its children, but those in the menu's list
        // are filled anyway (the game filled them through their own entry).
        static void RefreshWalk(IPanel p, bool reached, HashSet<IPanel> own)
        {
            bool ok = (reached || own.Contains(p)) && doRefresh(p);
            ILayoutPanel lp = p as ILayoutPanel;
            if (lp == null) return;
            foreach (IPanel c in lp.GetPanels()) RefreshWalk(c, ok, own);
        }

        static void PassPrefix() { depth++; }

        static Exception PassFinalizer(Exception __exception)
        {
            if (depth > 0) depth--;
            if (depth == 0 && made.Count > 0)
            {
                made.Clear();
                passes++;
                try
                {
                    if (skipped >= 500 && Time.realtimeSinceStartup >= nextLog)
                    {
                        nextLog = Time.realtimeSinceStartup + 30f;
                        BetterIAPlugin.Log.LogInfo("Menus built only once: " + created + " element(s) created, " + skipped + " duplicate creation(s) avoided (" + reset + " given back the size of a new element) in " + passes + " opening(s)");
                        skipped = 0; created = 0; passes = 0; reset = 0;
                    }
                }
                catch { }
            }
            return __exception;
        }

        // Element already created during this opening, and still there: no destruction and no new creation.
        static bool RequestPrefix(BasePanel __instance, out BasePanelComponent __state)
        {
            __state = null;
            try
            {
                if (depth <= 0 || active == null || !active.Value) return true;
                __state = __instance.BaseInstance;
                if (__state != null && made.Contains(__instance)) { skipped++; AsNew(__instance, __state); return false; }
            }
            catch { }
            return true;
        }

        // 1.41.2: the kept element's geometry back to its template's, as the game's new copy would have it
        static Func<BasePanel, Brix.External.Factories.Factory.AssetKey> keyOf;
        static bool keyTried;
        static void AsNew(BasePanel panel, BasePanelComponent kept)
        {
            try
            {
                if (!keyTried)
                {
                    keyTried = true;
                    MethodInfo g = AccessTools.PropertyGetter(typeof(BasePanel), "AssetKey");
                    // review: a DynamicMethod with callvirt, so that each panel kind's own AssetKey is read (virtual
                    // dispatch certain on the game's Mono; the getter is protected: skipVisibility)
                    if (g != null)
                    {
                        var dm = new System.Reflection.Emit.DynamicMethod("CSF_PanelAssetKey", typeof(Brix.External.Factories.Factory.AssetKey), new[] { typeof(BasePanel) }, typeof(FastMenusModule).Module, true);
                        var il = dm.GetILGenerator();
                        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                        il.Emit(System.Reflection.Emit.OpCodes.Callvirt, g);
                        il.Emit(System.Reflection.Emit.OpCodes.Ret);
                        keyOf = (Func<BasePanel, Brix.External.Factories.Factory.AssetKey>)dm.CreateDelegate(typeof(Func<BasePanel, Brix.External.Factories.Factory.AssetKey>));
                    }
                    if (keyOf == null) BetterIAPlugin.Log.LogWarning("Menus built only once: element template not readable, kept elements keep their size");
                }
                if (keyOf == null || kept == null) return;
                Brix.External.Factories.Factory.AssetKey key = keyOf(panel);
                if (key == null || !Brix.External.Factories.Factory.Exist(key)) return;   // checked first: no exception per element
                GameObject t = Brix.External.Factories.Factory.Peek(key);
                RectTransform src = t != null ? t.transform as RectTransform : null;
                RectTransform dst = kept.transform as RectTransform;
                if (src == null || dst == null) return;
                dst.anchorMin = src.anchorMin;
                dst.anchorMax = src.anchorMax;
                dst.pivot = src.pivot;
                dst.sizeDelta = src.sizeDelta;
                // review: the game's copy is made at the origin (Factory.Instantiate(asset, zero, identity)) then put
                // under its factory folder at the origin: position zero and no rotation, not the template's own
                dst.anchoredPosition3D = Vector3.zero;
                dst.localRotation = Quaternion.identity;
                dst.localScale = src.localScale;
                reset++;
            }
            catch { }
        }

        static void RequestPostfix(BasePanel __instance, BasePanelComponent __state, bool __runOriginal)
        {
            try
            {
                if (depth <= 0 || !__runOriginal || active == null || !active.Value) return;
                BasePanelComponent now = __instance.BaseInstance;
                if (now != null && !ReferenceEquals(now, __state)) { made.Add(__instance); created++; }
            }
            catch { }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            try { if (walkHarmony != null) walkHarmony.UnpatchSelf(); } catch { }
            depth = 0; made.Clear();
        }
    }
}
