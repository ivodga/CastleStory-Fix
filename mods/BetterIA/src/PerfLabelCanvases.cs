// Castle Story Fix - Better IA: hidden labels removed from UI drawing (Performance)
//
// Each unit or building with a label (name, bubble, icon, inventory...) carries an "Overhead" object: three to
// five nested canvases (root, ConstrainedContent, arrow, small arrows of the lines) and about twenty images and
// texts. ~230 in a game, most of them hidden. The game hides a label by setting the transparency of
// ConstrainedContent's group to 0 (OverheadDisplay.Show(false)): nothing is visible, but in Unity 5.6 these images and
// texts stay in the canvases: they are sorted, batched and drawn (at transparency 0) every frame, each
// label in its own sorting order.
// Here: when a label is hidden, its images and texts are "culled" (CanvasRenderer.cull, the switch
// Unity itself uses for what falls outside a mask: nothing else changes, neither the element, nor its layout, nor
// its animations). They are restored as soon as the label shows (Show(true)), before drawing.
// Clicks and hover: the UI raycaster (GraphicRaycaster) ignores a culled element. An element is
// therefore culled ONLY if the game could not hit it anyway: a group (CanvasGroup) above it, on the
// path the game's test follows (Graphic.Raycast, reread in this version's UnityEngine.UI), blocks rays
// (blocksRaycasts false). This is the case for Bricktron labels (name, icon, bubble, inventory: all non
// clickable); the clickable name of beacons, however, is never culled (it gets clicks and hover even hidden, as
// in the game). If this blocking goes away (Overhead.Interactible, or any other change, checked every
// frame), the element is restored right away.
// Display: an element is only culled if the transparency 0 of ConstrainedContent's group applies to it (no
// "ignoreParentGroups" group in between): it is already invisible. Every frame, before the canvases, if this
// transparency is no longer 0 (whoever changed it), everything is restored.
// Pool: when a UI object is returned to the pool (ObjectPoolSingleton.Release) from a culled label (a
// line, an inventory object, the label itself), everything culled in that label is restored
// first, so it never goes back culled elsewhere. Nothing is culled if there is a RectMask2D mask (which handles
// this switch itself), nor what someone else has already culled.
// Cost: examining a label that just hid is done before the canvases, at most ~0.4 ms per frame;
// then a very light check per culled label per frame.
// Setting off: everything is restored. Local display: nothing changes in the game or on the network.
// Deferred sorting order (if PerfLabels.cs calls it, see SortDeferred): for a fully culled label,
// the sorting order computed every frame is kept instead of being written (nothing is drawn or hittable), and written
// when it is restored: on screen, the same value as the game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Configuration;
using Brix.External.Factories;
using Brix.Lifecycle.Pooling;
using Brix.NewUI.OverheadDisplay;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CastleStoryFix
{
    public class PerfLabelCanvasesModule : MonoBehaviour
    {
        const double BudgetMs = 0.4;

        sealed class Entry
        {
            internal OverheadDisplay d;
            internal Transform root, content;
            internal CanvasGroup group;                                    // ConstrainedContent's group (transparency 0)
            internal readonly List<CanvasRenderer> culled = new List<CanvasRenderer>();
            internal readonly List<Graphic> graphics = new List<Graphic>(); // same order as culled
            internal readonly List<CanvasGroup> blockers = new List<CanvasGroup>(); // groups the raycast blocking depends on
            internal readonly HashSet<Graphic> seen = new HashSet<Graphic>(SameRef<Graphic>.Instance); // elements already examined
            internal bool complete;                                          // every element seen is culled
            internal bool deferred;
            internal int order;
        }

        static ConfigEntry<bool> active;
        static bool on;
        static Func<OverheadDisplay, Transform> contentOf;
        static Func<OverheadDisplay, Canvas> mainCanvasOf;
        static Func<Graphic, bool> vertsDirty, materialDirty;
        static readonly Dictionary<OverheadDisplay, Entry> entries = new Dictionary<OverheadDisplay, Entry>(SameRef<OverheadDisplay>.Instance);
        static readonly Dictionary<Transform, Entry> byTransform = new Dictionary<Transform, Entry>(SameRef<Transform>.Instance);
        static readonly List<OverheadDisplay> queue = new List<OverheadDisplay>();
        static readonly HashSet<OverheadDisplay> queued = new HashSet<OverheadDisplay>(SameRef<OverheadDisplay>.Instance);
        static readonly List<Entry> tmpEntries = new List<Entry>();
        static readonly List<Graphic> tmpGraphics = new List<Graphic>();
        static readonly List<Component> tmpComps = new List<Component>();
        static readonly List<RectMask2D> tmpMasks = new List<RectMask2D>();
        static readonly Stopwatch watch = new Stopwatch();
        static int errors;
        static bool hooked;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => { on = active.Value; if (!on) RestoreAll(); };
            harmony = new Harmony("castlestoryfix.betteria.perf.canevasetiquettes");
            try
            {
                contentOf = Fields.Getter<OverheadDisplay, Transform>("Content");
                mainCanvasOf = Fields.Getter<OverheadDisplay, Canvas>("MainCanvas");
                if (contentOf == null || mainCanvasOf == null) throw new Exception("Content / MainCanvas not found");
                vertsDirty = Fields.Getter<Graphic, bool>("m_VertsDirty");
                materialDirty = Fields.Getter<Graphic, bool>("m_MaterialDirty");
                if (vertsDirty == null || materialDirty == null) throw new Exception("Graphic.m_VertsDirty / m_MaterialDirty not found");
                // first everything that restores; last what culls (Show)
                harmony.Patch(Fields.Need(typeof(ObjectPoolSingleton), "Release", new[] { typeof(FactoryImprint) }),
                    prefix: new HarmonyMethod(typeof(PerfLabelCanvasesModule), "ReleasePrefix"));
                harmony.Patch(AccessTools.PropertySetter(typeof(Overhead), "Interactible") ?? throw new Exception("Overhead.Interactible not found"),
                    postfix: new HarmonyMethod(typeof(PerfLabelCanvasesModule), "InteractiblePostfix"));
                harmony.Patch(Fields.Need(typeof(OverheadDisplay), "OnDestroy", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLabelCanvasesModule), "DestroyPrefix"));
                HookFirst();
                hooked = true;
                harmony.Patch(Fields.Need(typeof(OverheadDisplay), "Show", new[] { typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(PerfLabelCanvasesModule), "ShowPostfix"));
                on = active.Value;
            }
            catch (Exception e)
            {
                on = false;
                if (hooked) { Canvas.willRenderCanvases -= BeforeCanvases; hooked = false; }
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Hidden labels removed from drawing: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // Our pass must run BEFORE the elements are rebuilt (CanvasUpdateRegistry.PerformUpdate, subscribed to the
        // same signal): an element restored here is then rebuilt in the same frame, as in the game.
        static void HookFirst()
        {
            var f = typeof(Canvas).GetField("willRenderCanvases", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Canvas.WillRenderCanvases ours = BeforeCanvases;
            if (f != null && f.FieldType == typeof(Canvas.WillRenderCanvases))
            {
                var existing = (Delegate)f.GetValue(null);
                f.SetValue(null, Delegate.Combine(ours, existing));
            }
            else Canvas.willRenderCanvases += ours; // fallback: after the other subscribers
        }

        // ---- API for the sorting order (PerfLabels.cs) ----
        // True: the label is fully culled, the order is kept and will be written when it is restored; do not
        // write it now. False: write it as usual.
        public static bool SortDeferred(OverheadDisplay d, int order)
        {
            if (!on || d == null) return false;
            Entry e;
            if (!entries.TryGetValue(d, out e) || !e.complete || e.culled.Count == 0) return false;
            e.order = order;
            e.deferred = true;
            return true;
        }

        // ---- hooks ----
        static void ShowPostfix(OverheadDisplay __instance, bool value)
        {
            try
            {
                if (__instance == null) return;
                if (value)
                {
                    Entry e;
                    if (entries.TryGetValue(__instance, out e)) Restore(e);
                    if (queued.Remove(__instance)) queue.Remove(__instance);
                    return;
                }
                if (!on) return;
                if (queued.Add(__instance)) queue.Add(__instance);
            }
            catch (Exception ex) { Report(ex); }
        }

        static void InteractiblePostfix(Overhead __instance)
        {
            try
            {
                if (entries.Count == 0 || __instance == null) return;
                Entry e = EntryAbove(__instance.transform);
                if (e == null) return;
                OverheadDisplay d = e.d;
                Restore(e);
                if (on && d != null && queued.Add(d)) queue.Add(d);
            }
            catch (Exception ex) { Report(ex); }
        }

        static void ReleasePrefix(FactoryImprint imprint)
        {
            if (entries.Count == 0) return;
            try
            {
                if ((object)imprint == null || imprint == null) return;
                Transform t = imprint.transform as RectTransform;
                if (t == null) return; // not a UI object
                Entry e = EntryAbove(t);
                if (e == null) return;
                OverheadDisplay d = e.d;
                bool root = ReferenceEquals(t, e.root);
                Restore(e);
                if (!root && on && d != null && queued.Add(d)) queue.Add(d);
            }
            catch (Exception ex) { Report(ex); }
        }

        static void DestroyPrefix(OverheadDisplay __instance)
        {
            try
            {
                Entry e;
                if (__instance != null && entries.TryGetValue(__instance, out e)) Restore(e);
                else if ((object)__instance != null) entries.Remove(__instance);
                if ((object)__instance != null && queued.Remove(__instance)) queue.Remove(__instance);
            }
            catch (Exception ex) { Report(ex); }
        }

        // label this transform belongs to (itself, or a parent: root or ConstrainedContent)
        static Entry EntryAbove(Transform t)
        {
            for (int i = 0; t != null && i < 16; i++, t = t.parent)
            {
                Entry e;
                if (byTransform.TryGetValue(t, out e)) return e;
            }
            return null;
        }

        // ---- before the canvases ----
        static void BeforeCanvases()
        {
            if (entries.Count == 0 && queue.Count == 0) return;
            try
            {
                if (!on) { RestoreAll(); return; }
                Check();
                if (queue.Count > 0) Examine();
            }
            catch (Exception ex) { Report(ex); }
        }

        // Each culled label: still at transparency 0 and still blocked for rays? Otherwise everything is restored.
        static void Check()
        {
            if (entries.Count == 0) return;
            tmpEntries.Clear();
            foreach (var kv in entries)
            {
                Entry e = kv.Value;
                bool ok = kv.Key != null && e.group != null && e.group.alpha == 0f;
                for (int i = 0; ok && i < e.blockers.Count; i++)
                {
                    CanvasGroup g = e.blockers[i];
                    ok = g != null && !g.blocksRaycasts;
                }
                if (!ok) tmpEntries.Add(e);
            }
            for (int i = 0; i < tmpEntries.Count; i++)
            {
                OverheadDisplay d = tmpEntries[i].d;
                Restore(tmpEntries[i]);
                if (d != null && queued.Add(d)) queue.Add(d);
            }
            tmpEntries.Clear();
        }

        static void Examine()
        {
            watch.Reset();
            watch.Start();
            double limit = BudgetMs * Stopwatch.Frequency / 1000.0;
            int n = 0;
            while (queue.Count > 0)
            {
                if (n > 0 && watch.ElapsedTicks > limit) break;
                int last = queue.Count - 1;
                OverheadDisplay d = queue[last];
                queue.RemoveAt(last);
                queued.Remove(d);
                n++;
                if (d == null)
                {
                    Entry dead;
                    if (entries.TryGetValue(d, out dead)) Restore(dead); // also removes its transforms from byTransform
                    continue;
                }
                try { Cull(d); }
                catch (Exception ex)
                {
                    Entry e;
                    if (entries.TryGetValue(d, out e)) Restore(e);
                    Report(ex);
                }
            }
            watch.Stop();
        }

        static readonly Predicate<Graphic> IsDead = g => g == null;

        // Culls the label's elements that are invisible and that the game's rays cannot hit.
        static void Cull(OverheadDisplay d)
        {
            Transform content = contentOf(d);
            if (content == null) return;
            CanvasGroup group = content.GetComponent<CanvasGroup>(); // the group Show sets
            if (group == null || group.alpha != 0f || !content.gameObject.activeInHierarchy) return;
            // a RectMask2D handles the switch itself: left alone
            if (content.GetComponentInParent<RectMask2D>() != null) return;
            tmpMasks.Clear();
            content.GetComponentsInChildren<RectMask2D>(true, tmpMasks);
            bool masked = tmpMasks.Count > 0;
            tmpMasks.Clear();
            if (masked) return;

            Entry e;
            if (!entries.TryGetValue(d, out e))
            {
                e = new Entry { d = d, root = d.transform, content = content, group = group, complete = true };
                entries[d] = e;
                byTransform[e.root] = e;
                byTransform[content] = e;
            }
            else if (!ReferenceEquals(e.content, content) || !ReferenceEquals(e.group, group))
            {
                Restore(e);
                Cull(d);
                return;
            }
            else
            {
                // label still hidden whose elements were destroyed (order queue...): dead references removed
                for (int i = e.culled.Count - 1; i >= 0; i--)
                    if (e.culled[i] == null || e.graphics[i] == null) { e.culled.RemoveAt(i); e.graphics.RemoveAt(i); }
                e.seen.RemoveWhere(IsDead);
            }

            // active elements only: the inactive templates the game copies (Instantiate) are never culled
            tmpGraphics.Clear();
            content.GetComponentsInChildren<Graphic>(false, tmpGraphics);
            for (int i = 0; i < tmpGraphics.Count; i++)
            {
                Graphic g = tmpGraphics[i];
                if (g == null || e.seen.Contains(g)) continue;
                e.seen.Add(g);
                CanvasGroup blocker;
                if (!Invisible(g.transform, content) || !Blocks(g.transform, out blocker)) { e.complete = false; continue; }
                CanvasRenderer r = g.canvasRenderer;
                if (r == null || r.cull) { e.complete = false; continue; } // already culled by someone else: left alone
                r.cull = true;
                e.culled.Add(r);
                e.graphics.Add(g);
                if (!e.blockers.Contains(blocker)) e.blockers.Add(blocker);
            }
            tmpGraphics.Clear();
            // the entry stays even with nothing culled: the elements seen are not examined again at the next Show(false)
        }

        // The transparency 0 of ConstrainedContent's group applies: no "ignoreParentGroups" group
        // between the element (included) and ConstrainedContent (excluded).
        static bool Invisible(Transform t, Transform content)
        {
            for (; t != null; t = t.parent)
            {
                if (ReferenceEquals(t, content)) return true;
                tmpComps.Clear();
                t.GetComponents(tmpComps);
                for (int i = 0; i < tmpComps.Count; i++)
                {
                    CanvasGroup g = tmpComps[i] as CanvasGroup;
                    if (g != null && g.ignoreParentGroups) { tmpComps.Clear(); return false; }
                }
            }
            tmpComps.Clear();
            return false; // not under ConstrainedContent
        }

        // Replays the walk of Graphic.Raycast (UnityEngine.UI 5.6): true if a group blocks rays, whatever the
        // point aimed at. (In Unity 5.6, CanvasGroup has no enabled switch: a group always acts.)
        static bool Blocks(Transform t, out CanvasGroup blocker)
        {
            blocker = null;
            bool ignoreParents = false;
            bool goOn = true;
            while (t != null)
            {
                tmpComps.Clear();
                t.GetComponents(tmpComps);
                for (int i = 0; i < tmpComps.Count; i++)
                {
                    Component c = tmpComps[i];
                    Canvas cv = c as Canvas;
                    if (cv != null && cv.overrideSorting) goOn = false;
                    CanvasGroup g = c as CanvasGroup;
                    if (g == null) continue; // other filters (images...): they can only refuse more
                    bool evaluated;
                    if (!ignoreParents && g.ignoreParentGroups) { ignoreParents = true; evaluated = true; }
                    else evaluated = !ignoreParents;
                    if (evaluated && !g.blocksRaycasts) { blocker = g; tmpComps.Clear(); return true; }
                }
                t = goOn ? t.parent : null;
            }
            tmpComps.Clear();
            return false;
        }

        static void Restore(Entry e)
        {
            // A culled element is not rebuilt by Unity (Graphic.Rebuild returns right away): its changes
            // stay pending (m_VertsDirty / m_MaterialDirty). Restored, it is registered again for rebuilding, as
            // Unity 5.6 does (MaskableGraphic.UpdateCull: unconditional SetVerticesDirty as soon as cull changes, and
            // only if the element is active).
            for (int i = 0; i < e.culled.Count; i++)
            {
                CanvasRenderer r = e.culled[i];
                try
                {
                    if (r == null || !r.cull) continue;
                    r.cull = false;
                    Graphic g = e.graphics[i];
                    if (g != null && g.IsActive()) g.SetVerticesDirty();
                }
                catch { }
            }
            e.culled.Clear();
            e.graphics.Clear();
            e.blockers.Clear();
            e.seen.Clear();
            if (e.deferred)
            {
                e.deferred = false;
                try
                {
                    Canvas c = e.d != null ? mainCanvasOf(e.d) : null;
                    if (c != null && c.sortingOrder != e.order) c.sortingOrder = e.order;
                }
                catch { }
            }
            e.complete = true;
            if ((object)e.d != null) entries.Remove(e.d);
            if ((object)e.root != null) byTransform.Remove(e.root);
            if ((object)e.content != null) byTransform.Remove(e.content);
        }

        static void RestoreAll()
        {
            tmpEntries.Clear();
            tmpEntries.AddRange(entries.Values);
            for (int i = 0; i < tmpEntries.Count; i++) { try { Restore(tmpEntries[i]); } catch { } }
            tmpEntries.Clear();
            entries.Clear();
            byTransform.Clear();
            queue.Clear();
            queued.Clear();
        }

        static void Report(Exception ex)
        {
            if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Hidden labels removed from drawing: " + ex.Message);
        }

        void OnDestroy()
        {
            on = false;
            if (hooked) { try { Canvas.willRenderCanvases -= BeforeCanvases; } catch { } hooked = false; }
            try { RestoreAll(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
