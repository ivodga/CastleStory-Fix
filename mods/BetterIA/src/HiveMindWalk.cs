// Castle Story Fix - Better IA: walking access for the construction Hive mind.
//
// The game's criterion: its build-site search (BuildGoalFinder) starts from the worker, walks the navigation graph with
// its passage rules, within the build-site zone (ConstrainBounds), and only keeps the blocks for which it reaches an
// access cell. Here, the same walk: same game classes and same visit, so the mods' hooks apply
// (Echelles/Ladders makes it discover the upper sections). Zone: all the blocks of the build site, plus 24 cells.
// A block is only given if this walk reaches one of its access cells.
// Cost:
//  - one walk serves all the workers it crossed (they reach the same things); a new one is only started
//    for a worker that no recent walk crossed (in practice one per build site);
//  - one walk at a time, spread over several frames (1.5 ms per frame at most); the worker waits one tick at a time;
//  - valid until the next graph change (block placed or destroyed; 1.5 s after at the earliest), 30 s at most;
//  - no walk for a worker who could do no block (material, tool).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Brix.Game.AI;
using Brix.Game.Components;
using Brix.Game.Components.Volumes;
using Brix.Pathfinding;
using Brix.Pathfinding.Test;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    static class WalkDistances
    {
        const double BudgetMs = 1.5;
        const float MinAgeOnGraphChange = 1.5f, MaxAge = 30f;
        const int MaxEntries = 16;

        sealed class Entry
        {
            public readonly HashSet<GameObject> Reached = new HashSet<GameObject>(); // objects with a reached access cell
            public readonly HashSet<PathNode> Visited = new HashSet<PathNode>();                   // nodes crossed
            public float At = -1000f;
            public int Graph;
            public bool Done;
            public Bounds Zone;
        }

        sealed class Accepter : PathSimplifiedAccepter
        {
            public override bool Visit(PathNode node)
            {
                if (node.AccessCount <= 0 || node.Lod != 0) return false;
                HashSet<IVolume> vols;
                if (!TestPathfinding.Instance.AccessPositions.TryGetValue(node.RepresentativePosition, out vols)) return false;
                foreach (IVolume v in vols)
                {
                    if (gameVisit != null) gameVisit(finder, v); // game (and mods) visit; the postfix records the object
                    else Record(v);
                }
                return false;
            }
        }

        static readonly List<Entry> entries = new List<Entry>();
        static readonly LinkedList<Labor> waiting = new LinkedList<Labor>();
        static readonly HashSet<Labor> queued = new HashSet<Labor>();
        static readonly Dictionary<Labor, Bounds> wanted = new Dictionary<Labor, Bounds>();
        static Entry current;

        static TestPathfinding seenTp;
        static BuildGoalFinder finder;
        static Accepter accepter;
        static PathSimplifiedSearch search;
        static readonly HashSet<PathNode> searched = new HashSet<PathNode>();
        static Action<BuildGoalFinder, IVolume> gameVisit;
        static HashSet<GameObject> recording;
        static int failures;
        static bool broken;
        static int frame = -1;
        static double frameMs;
        static readonly Stopwatch sw = new Stopwatch();
        public static int Graph; // changed at every navigation graph rebuild

        public static void Init(Harmony h)
        {
            try
            {
                MethodInfo visit = AccessTools.Method(typeof(BuildGoalFinder), "Visit", new[] { typeof(IVolume) });
                if (visit != null)
                {
                    gameVisit = (Action<BuildGoalFinder, IVolume>)Delegate.CreateDelegate(typeof(Action<BuildGoalFinder, IVolume>), visit);
                    h.Patch(visit, postfix: new HarmonyMethod(typeof(WalkDistances), "VisitPostfix"));
                }
            }
            catch (Exception e) { gameVisit = null; HiveMindModule.Log.LogWarning("Hive mind: game visit not hooked (" + e.Message + "), direct recording"); }
            try
            {
                MethodInfo refresh = AccessTools.Method(typeof(TestPathfinding), "RefreshLod");
                if (refresh != null) h.Patch(refresh, postfix: new HarmonyMethod(typeof(WalkDistances), "GraphChanged"));
            }
            catch (Exception e) { HiveMindModule.Log.LogWarning("Hive mind: navigation graph tracking not hooked (" + e.Message + ")"); }
        }

        static void GraphChanged() { Graph++; }

        static void VisitPostfix(BuildGoalFinder __instance, IVolume __0)
        {
            if (recording == null || __instance != finder || __0 == null) return;
            try { Record(__0); } catch { }
        }

        static void Record(IVolume v)
        {
            GameObject go = v.GameObject;
            if (go != null && recording != null) recording.Add(go);
        }

        public static bool Available { get { return !broken; } }

        static bool Covers(Bounds have, Bounds want) { return have.Contains(want.min) && have.Contains(want.max); }

        static bool Fresh(Entry e, float now)
        {
            if (!e.Done || now < e.At || now - e.At > MaxAge) return false;
            return e.Graph == Graph || now - e.At < MinAgeOnGraphChange;
        }

        // worker's node (or one of its parents, the walk goes through grouped nodes) crossed by this walk
        static bool Reached(Entry e, Labor labor)
        {
            if (labor.presence == null) return false;
            PathNode n = labor.presence.CurrentPathNode;
            for (int i = 0; n != null && i < 12; i++, n = n.ParentNode) if (e.Visited.Contains(n)) return true;
            return false;
        }

        static Entry Covering(Labor labor, Bounds zone, float now)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                Entry e = entries[i];
                if (Fresh(e, now) && Covers(e.Zone, zone) && Reached(e, labor)) return e;
            }
            return null;
        }

        // Objects reached on foot from this worker (true), or false: a walk is started or in progress, wait.
        public static bool TryGet(Labor labor, Bounds zone, float now, out HashSet<GameObject> reached)
        {
            reached = null;
            if (broken) return false;
            CheckMap();
            Entry e = Covering(labor, zone, now);
            if (e != null) { reached = e.Reached; return true; }
            wanted[labor] = zone;
            if (queued.Add(labor))
            {
                // a worker already carrying pieces goes first (he waits with full arms)
                if (labor.recepteur != null && !labor.recepteur.IsEmpty()) waiting.AddFirst(labor); else waiting.AddLast(labor);
            }
            Step(now);
            e = Covering(labor, zone, now);
            if (e != null) { reached = e.Reached; return true; }
            return false;
        }

        static void CheckMap()
        {
            TestPathfinding tp = TestPathfinding.Instance;
            if (tp == seenTp) return;
            // new map: nothing of the old one is kept (its graph included)
            seenTp = tp;
            finder = null; accepter = null; search = null; searched.Clear();
            entries.Clear(); waiting.Clear(); queued.Clear(); wanted.Clear(); current = null; recording = null;
            failures = 0; broken = false;
        }

        // Advances the pending walks, 1.5 ms per frame at most (called every frame and on every request).
        public static void Step(float now)
        {
            if (broken) return;
            if (Time.frameCount != frame) { frame = Time.frameCount; frameMs = 0; }
            if (frameMs >= BudgetMs) return;
            TestPathfinding tp = TestPathfinding.Instance;
            if (tp == null) return;
            CheckMap();
            if (current == null && waiting.Count == 0) return;
            sw.Reset(); sw.Start();
            try
            {
                while (sw.Elapsed.TotalMilliseconds + frameMs < BudgetMs)
                {
                    if (current == null)
                    {
                        if (waiting.Count == 0) break;
                        // like the game: no walk while the graph is being updated
                        if (tp.DirtyVoxels.Count > 0 || tp.QueuedVoxels.Count > 0) break;
                        Labor l = waiting.First.Value; waiting.RemoveFirst();
                        queued.Remove(l);
                        if (l.IsNullOrReleased()) continue;
                        Bounds zone;
                        if (!wanted.TryGetValue(l, out zone)) zone = new Bounds(l.transform.position, Vector3.one * 48f);
                        if (Covering(l, zone, now) != null) continue; // a walk done in the meantime already covers it
                        if (!Start(l, zone, now)) continue;
                    }
                    if (current.Graph != Graph) { AbortCurrent(); continue; } // graph changed halfway: abandoned, asked again
                    bool more = true;
                    for (int i = 0; i < 64 && more; i++) more = search.MoveNext();
                    if (!more) Finish();
                }
            }
            catch (Exception ex)
            {
                AbortCurrent();
                if (++failures >= 5)
                {
                    broken = true;
                    HiveMindModule.Log.LogWarning("Hive mind: walking access unavailable for this game, game criterion (regions) only (" + ex.Message + ")");
                }
            }
            finally
            {
                sw.Stop();
                frameMs += sw.Elapsed.TotalMilliseconds;
            }
        }

        static bool Start(Labor l, Bounds zone, float now)
        {
            TestPathfinding tp = TestPathfinding.Instance;
            if (l.presence == null) return false;
            PathNode origin = l.presence.CurrentPathNode;
            if (origin == null) return false;
            if (finder == null)
            {
                finder = new BuildGoalFinder();
                accepter = new Accepter();
                search = new PathSimplifiedSearch(finder.FindAllQueue, finder.FindAllBuilder, accepter, searched);
            }
            var e = new Entry();
            zone.Encapsulate(new Bounds(l.transform.position, Vector3.one * 8f));
            e.Zone = zone; e.At = now; e.Graph = Graph;
            current = e;
            recording = e.Reached;
            finder.Character = l;
            finder.ProjecTransform = null; // the game visit stops at its build-site filter: no result, nothing extra read
            finder.Fetchables = null;
            finder.SearchBounds = zone;    // build-site zone, like the game
            finder.VisitedVolumes.Clear();
            finder.Results.Clear();
            search.Clear();
            finder.FindAllBuilder.Reset(tp.terrainLod, -1);
            search.Start(origin);
            return true;
        }

        static void Finish()
        {
            Entry e = current;
            if (e != null)
            {
                foreach (PathNode n in searched) e.Visited.Add(n);
                e.Done = true;
                // most recent first; old and stale ones go
                entries.Insert(0, e);
                for (int i = entries.Count - 1; i >= 0; i--)
                    if (i >= MaxEntries || (entries[i].Graph != Graph && entries[i] != e && Time.time - entries[i].At > MinAgeOnGraphChange)) entries.RemoveAt(i);
            }
            AbortCurrent();
        }

        static void AbortCurrent()
        {
            current = null; recording = null;
            try
            {
                if (search != null) search.Clear();
                if (finder != null) { finder.Character = null; finder.VisitedVolumes.Clear(); finder.Results.Clear(); }
            }
            catch { }
        }

        static float lastPrune;
        static readonly List<Labor> dead = new List<Labor>();
        public static void Prune(float now)
        {
            if (now - lastPrune < 10f && now >= lastPrune) return;
            lastPrune = now;
            for (int i = entries.Count - 1; i >= 0; i--) if (!Fresh(entries[i], now)) entries.RemoveAt(i);
            dead.Clear();
            foreach (var kv in wanted) if (kv.Key.IsNullOrReleased() || !queued.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var l in dead) wanted.Remove(l);
            dead.Clear();
        }
    }
}
