// Castle Story Fix - Better IA: central dispatch of the other tasks (quarries, levelling, tunnels, harvests,
// repairs, cleanup) - extension of the construction Hive mind.
//
// The game: each worker looking for work in one of these projects copies the list of ALL the project's tasks
// (thousands of blocks for a quarry), then examines them one by one (IsMatchFor, PriorityFor) over several ticks.
// Two workers often aim at the same task; the second is refused ("too many people") and starts over.
// Here, for each project:
//  - the task list (same providers as the game, IGoalProvider.GetAll) is kept up to date at most every 0.5 s
//    and shared by all workers, with the position of each task;
//  - a worker asking for work gets, right away, the best task by the game's rules: the same
//    checks (IsValid, IsMatchFor) and the same priority (PriorityFor, highest wins). To avoid examining
//    everything, tasks are ordered by the fixed part of their game priority (quarry: height x 10,000,
//    dig from the top; levelling: load carried then height; tunnel stairs: first), then by
//    distance, and examined in batches of 12 until found (the whole list if needed, spread over several requests
//    at 1 ms at most). The variable part of the game's priority is the distance (and a penalty if someone already
//    works there), hence the same choice;
//  - a given task is reserved for its worker until he starts it (1.5 s at most): the others no longer
//    aim at it (no more duplicates, fewer chained refusals).
// No search left to the game anymore: if nothing fits after the whole list, the worker gets the game's answer
// "nothing to do" (and the same list is not rebuilt for 2 s).
// Covered by the shared "HiveMind" setting (off: original game choice). Host only (the AI only runs there).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Game.Components;
using HarmonyLib;
using Motus.Behavior;
using UnityEngine;

namespace CastleStoryFix
{
    public class HiveMindTasksModule : MonoBehaviour
    {
        internal static ConfigEntry<bool> Quarry, Landscape, Tunnel, Harvest, Repair, Cleanup;

        void Awake()
        {
            // shared "HiveMind" switch (ModSettings.cs): former settings one per task, all on
            Quarry = Landscape = Tunnel = Harvest = Repair = Cleanup = ModSettings.HiveMind;
            var h = new Harmony("castlestoryfix.hivemind.taches");
            int ok = 0;
            ok += TaskDispatch.Hook(h, typeof(MineProject), Quarry);
            ok += TaskDispatch.Hook(h, typeof(LandscapeProject), Landscape);
            ok += TaskDispatch.Hook(h, typeof(TunnelProject), Tunnel);
            ok += TaskDispatch.Hook(h, typeof(HarvestProject), Harvest);
            ok += TaskDispatch.Hook(h, typeof(RepairProject), Repair);
            ok += TaskDispatch.Hook(h, typeof(CleanupProject), Cleanup);
            BetterIAPlugin.Log.LogInfo("Dispatch of the other tasks: " + ok + " project kind(s) out of 6 hooked");
        }

        int tickErrors;
        void Update()
        {
            try { TaskDispatch.Tick(Time.time); }
            catch (Exception e) { if (tickErrors++ < 3) BetterIAPlugin.Log.LogWarning("Task dispatch: maintenance error (" + e.Message + ")"); }
        }
    }

    static class TaskDispatch
    {
        const float PoolRefresh = 0.5f, ReservationLifetime = 1.5f;
        const int Batch = 12;

        static readonly Dictionary<Type, ConfigEntry<bool>> enabled = new Dictionary<Type, ConfigEntry<bool>>();
        static FieldInfo fiErrorStore;
        static Func<Project, AIErrorsStore> errorStoreRef;   // accessor compiled once (before: reflection on every decision)
        static MethodInfo miProviders;
        static Func<LandscapeGoal, Labor, int> carriedOf; // load carried (levelling)
        static readonly Action<Var<Goal>, Goal> SetResult = (r, g) => ((AbstractVar<Goal>)r).Set(g);

        internal static int Hook(Harmony h, Type project, ConfigEntry<bool> setting)
        {
            try
            {
                if (fiErrorStore == null)
                {
                    fiErrorStore = AccessTools.Field(typeof(Project), "errorStore");
                    if (fiErrorStore != null) errorStoreRef = Fields.Getter<Project, AIErrorsStore>("errorStore");
                    if (fiGoalWorkers == null) fiGoalWorkers = AccessTools.Field(typeof(Goal), "workers");
                    miProviders = AccessTools.Method(typeof(Project), "GetGoalProviders");
                    MethodInfo mg = AccessTools.Method(typeof(LandscapeGoal), "AmountOfGarnotteCarried", new[] { typeof(Labor) });
                    if (mg != null && mg.ReturnType == typeof(int)) carriedOf = (Func<LandscapeGoal, Labor, int>)Delegate.CreateDelegate(typeof(Func<LandscapeGoal, Labor, int>), mg);
                    if (fiErrorStore == null || miProviders == null) throw new Exception("game member not found");
                }
                MethodInfo m = AccessTools.Method(project, "SelectBestGoal", new[] { typeof(Labor), typeof(Var<Goal>) });
                if (m == null || m.DeclaringType != project) throw new Exception("SelectBestGoal not found");
                enabled[project] = setting;
                // last: another mod that already takes over this choice (Incendies: "Extinguish" task, a repair
                // project) goes first, and then nothing is touched (__runOriginal false)
                var hm = new HarmonyMethod(typeof(TaskDispatch), "Prefix");
                hm.priority = Priority.Last;
                h.Patch(m, prefix: hm);
                return 1;
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Task dispatch: " + project.Name + " not hooked, original game choice (" + e.Message + ")");
                return 0;
            }
        }

        // ------------------------------------------------------------------ shared task list of a project
        sealed class Pool
        {
            public readonly List<Goal> Goals = new List<Goal>();
            public readonly List<Vector3> Pos = new List<Vector3>();
            public readonly List<Transform> Parent = new List<Transform>();
            public readonly List<long> Key = new List<long>();      // fixed part of the priority (excluding load carried)
            public readonly List<byte> Kind = new List<byte>();     // 0 other, 1 level: dig, 2 level: fill
            public float RefreshedAt = -1000f;
            public int FirstLandscape = -1;
            public readonly List<Goal> Buffer = new List<Goal>();
        }

        static readonly Dictionary<Project, Pool> pools = new Dictionary<Project, Pool>();

        static void Refresh(Project p, Pool pool, float now)
        {
            pool.RefreshedAt = now;
            pool.Goals.Clear(); pool.Pos.Clear(); pool.Parent.Clear(); pool.Key.Clear(); pool.Kind.Clear(); pool.FirstLandscape = -1;
            bool harvest = p is HarvestProject;
            var providers = miProviders.Invoke(p, null) as List<IGoalProvider>;
            if (providers == null) return;
            pool.Buffer.Clear();
            for (int i = 0; i < providers.Count; i++) if (providers[i] != null) providers[i].GetAll(pool.Buffer);
            for (int i = 0; i < pool.Buffer.Count; i++)
            {
                Goal g = pool.Buffer[i];
                if (g == null || g.IsNullOrReleased()) continue; // like GoalsNeedingEvaluation (IsValid: checked again at examination)
                Transform t = g.transform;
                Vector3 pos = t.position;
                long key = 0; byte kind = 0;
                var lg = g as LandscapeGoal;
                if (lg != null)
                {
                    int y = Mathf.FloorToInt(pos.y);
                    if (lg.IsDig) { kind = 1; key = (long)y * 1024562L; }
                    else if (lg.IsFill) { kind = 2; key = (long)(1048 - y) * 1024562L; }
                    if (pool.FirstLandscape < 0) pool.FirstLandscape = pool.Goals.Count;
                }
                else if (g is BuildStairsGoal) key = 10000000L;
                else if (g is BuildGoal)
                {
                    // repairs: rebuilding comes before repairing, lowest layer first, not above a hole (game: ~+1000)
                    key = 1000000L + Dispatcher.StaticScoreOf((BuildGoal)g, now);
                }
                else if (harvest)
                {
                    // harvests, game order: pick-up, then litter, then plants, then trees
                    if (g is CleanUpGoal) key = 3L << 40;
                    else if (g is LitterGoal) key = 2L << 40;
                    else if (g is NatureHarvestGoal) key = 1L << 40;
                }
                else
                {
                    var dg = g as DigGoal;
                    if (dg != null && dg.UseHeightAdjustment) key = (long)(int)pos.y * 10000L;
                }
                pool.Goals.Add(g); pool.Pos.Add(pos); pool.Parent.Add(t.parent); pool.Key.Add(key); pool.Kind.Add(kind);
            }
            pool.Buffer.Clear();
        }

        // ------------------------------------------------------------------ reservations
        sealed class Reservation { public Labor Labor; public Goal Goal; public float Time; public bool Started; }
        static readonly Dictionary<Goal, Reservation> byGoal = new Dictionary<Goal, Reservation>();
        static readonly Dictionary<Labor, Reservation> byLabor = new Dictionary<Labor, Reservation>();
        // task given then asked again without being started: set aside 5 s for this worker (no loop)
        static readonly Dictionary<long, float> failedPairs = new Dictionary<long, float>();
        static long PairKey(Labor l, Goal g) { return ((long)l.GetInstanceID() << 32) ^ (uint)g.GetInstanceID(); }
        static bool FailedRecently(Labor l, Goal g, float now)
        {
            float t;
            return failedPairs.Count > 0 && failedPairs.TryGetValue(PairKey(l, g), out t) && now - t < 5f && now >= t;
        }

        static bool TaskFrom(Task t, GameObject go) { return t != null && t.Giver != null && t.Giver == go; }

        static bool Alive(Reservation r, float now)
        {
            if (r.Started || now - r.Time > ReservationLifetime) return false;
            if (r.Labor.IsNullOrReleased() || r.Goal.IsNullOrReleased()) return false;
            GameObject go = r.Goal.gameObject;
            if (TaskFrom(r.Labor.CurrentTask, go) || TaskFrom(r.Labor.PendingTask, go)) { r.Started = true; return false; } // started: the game takes over
            return true;
        }

        static void Release(Labor l)
        {
            Reservation r;
            if (!byLabor.TryGetValue(l, out r)) return;
            byLabor.Remove(l);
            Reservation g;
            if (byGoal.TryGetValue(r.Goal, out g) && g == r) byGoal.Remove(r.Goal);
        }

        // ------------------------------------------------------------------ ghost workers (1.30.1)
        // The game registers a worker in Goal.workers when it creates his task (Goal.WrapTask) and only removes him at the
        // end of the task (Goal.EndWork). A task lost before finishing (worker dead, moved to another project, player order
        // before the start...) leaves the worker registered forever: IsMatchFor then answers "too many people" to all the
        // others (repairs: one task = one worker), and the task is never done again. Measured: repairs marked
        // but never given, every worker refused "##thought_already_enough_workers_doing_goal".
        // Here, before examining a task that has another worker registered: a registered worker who is dead, or whose
        // current task and pending task both do not come from this task, and who has no live reservation on it, is a ghost
        // if he stays so for 3 s in a row (margin between creating the task and handing it to the worker); he is then removed
        // from the list, as Goal.EndWork would do. (Same rule as for construction: HiveMind.IsRealWorker.)
        static FieldInfo fiGoalWorkers;
        static readonly Dictionary<long, float> ghostSince = new Dictionary<long, float>();
        static readonly List<Labor> ghostBuf = new List<Labor>();
        static float nextGhostLog;
        const float GhostGrace = 3f;
        static void PurgeGhosts(Goal g, Labor asking, float now)
        {
            var list = fiGoalWorkers != null ? fiGoalWorkers.GetValue(g) as List<Labor> : null;
            if (list == null || list.Count == 0) return;
            GameObject go = g.gameObject;
            ghostBuf.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                Labor w = list[i];
                if (w == asking) continue;
                bool dead = w == null || w.IsNullOrReleased();
                long key = dead ? ((long)g.GetInstanceID() << 32) ^ 0xFFFFFFFFL : PairKey(w, g);
                Reservation r;
                bool real = !dead && (TaskFrom(w.CurrentTask, go) || TaskFrom(w.PendingTask, go)
                                      || (byGoal.TryGetValue(g, out r) && r.Labor == w && Alive(r, now)));
                if (real) { ghostSince.Remove(key); continue; }
                float since;
                if (!ghostSince.TryGetValue(key, out since)) { ghostSince[key] = now; continue; }
                if (now - since >= GhostGrace || now < since) { ghostBuf.Add(w); ghostSince.Remove(key); }
            }
            for (int i = 0; i < ghostBuf.Count; i++)
            {
                Labor w = ghostBuf[i];
                list.Remove(w);
                if (now >= nextGhostLog)
                {
                    nextGhostLog = now + 10f;
                    string who = w == null || w.IsNullOrReleased() ? "a vanished worker" : w.name;
                    BetterIAPlugin.Log.LogInfo("Task dispatch: " + who + " stayed registered on " + g.GetType().Name + " " + HiveMindTrace.Pos(g)
                        + " without working on it (task lost): removed, the task is free again");
                }
            }
            ghostBuf.Clear();
            if (ghostSince.Count > 4096) ghostSince.Clear();
        }

        static bool ReservedForOther(Goal g, Labor l, float now)
        {
            Reservation r;
            if (!byGoal.TryGetValue(g, out r) || r.Labor == l) return false;
            if (Alive(r, now)) return true;
            Release(r.Labor);
            return false;
        }

        // ------------------------------------------------------------------ choice
        // A worker's search in a project: the project's full list, best tier first, and within each
        // tier the nearest first (a tier is only sorted when examined), in batches of 12, to the
        // end if needed. If it is long, it is spread out: 1 ms at most per pass, then the worker waits a tick and
        // resumes where it stopped (like the game's search). One search per worker per project.
        sealed class Search
        {
            public Project Project;
            public Labor Labor;
            public readonly List<Goal> Goals = new List<Goal>();
            public readonly List<Transform> Parent = new List<Transform>();
            public readonly List<long> Key = new List<long>();
            public readonly List<float> Dist = new List<float>();
            public readonly List<long> Tiers = new List<long>();   // tiers, from best to worst
            public readonly List<int> Order = new List<int>();     // indexes of the current tier, sorted by distance
            public int TierIndex, Cursor;
            public float StartedAt, ExhaustedAt;
            public bool Exhausted, Started;
        }
        static readonly Dictionary<long, Search> searches = new Dictionary<long, Search>();

        static long SKey(Labor l, Project p) { return ((long)l.GetInstanceID() << 32) ^ (uint)p.GetInstanceID(); }
        const float SearchMaxAge = 60f, ExhaustedFor = 2f; // a search in progress is not restarted until it has finished
        const double BudgetMs = 1.0;

        sealed class DistCmp : IComparer<int>
        {
            public List<float> Dist;
            public int Compare(int a, int b) { return Dist[a].CompareTo(Dist[b]); }
        }
        static readonly DistCmp distCmp = new DistCmp();
        static readonly HashSet<long> tierSet = new HashSet<long>();
        sealed class DescCmp : IComparer<long> { public int Compare(long a, long b) { return b.CompareTo(a); } }
        static readonly DescCmp Desc = new DescCmp();

        static void StartSearch(Search s, Project p, Pool pool, Labor labor, float now)
        {
            s.Project = p; s.Labor = labor; s.Cursor = 0; s.TierIndex = -1; s.StartedAt = now; s.Exhausted = false; s.Started = true;
            s.Goals.Clear(); s.Parent.Clear(); s.Key.Clear(); s.Dist.Clear(); s.Tiers.Clear(); s.Order.Clear();
            int n = pool.Goals.Count;
            if (n == 0) return;
            Vector3 lp = labor.transform.position;
            // levelling: the load carried decides what goes first (game bonus: dig empty-handed, fill when loaded)
            bool carries = false;
            if (carriedOf != null && pool.FirstLandscape >= 0)
                for (int i = pool.FirstLandscape; i < n; i++)
                {
                    var lg = pool.Goals[i] as LandscapeGoal;
                    if (lg != null && !lg.IsNullOrReleased()) { carries = carriedOf(lg, labor) > 10; break; }
                }
            tierSet.Clear();
            for (int i = 0; i < n; i++)
            {
                long k = KeyOf(pool, i, carries);
                s.Goals.Add(pool.Goals[i]); s.Parent.Add(pool.Parent[i]); s.Key.Add(k); s.Dist.Add((pool.Pos[i] - lp).sqrMagnitude);
                if (tierSet.Add(k)) s.Tiers.Add(k);
            }
            s.Tiers.Sort(Desc);
        }

        // moves to the next tier: its tasks, sorted by distance
        static bool NextTier(Search s)
        {
            s.Order.Clear(); s.Cursor = 0;
            while (++s.TierIndex < s.Tiers.Count)
            {
                long t = s.Tiers[s.TierIndex];
                for (int i = 0; i < s.Goals.Count; i++) if (s.Key[i] == t) s.Order.Add(i);
                if (s.Order.Count == 0) continue;
                distCmp.Dist = s.Dist;
                s.Order.Sort(distCmp);
                return true;
            }
            return false;
        }

        // Returns the chosen task, or null: "paused" true if the search is not over (it resumes at the next tick).
        static Goal Choose(Project p, Pool pool, Labor labor, AIErrorsStore errors, float now, out bool paused)
        {
            paused = false;
            Search s;
            long key = SKey(labor, p);
            if (!searches.TryGetValue(key, out s)) { s = new Search(); searches[key] = s; }
            bool stale = !s.Started || s.Project != p || now < s.StartedAt || now - s.StartedAt > SearchMaxAge
                         || (s.Exhausted && (now - s.ExhaustedAt > ExhaustedFor || now < s.ExhaustedAt));
            if (stale) StartSearch(s, p, pool, labor, now);
            if (s.Exhausted) return null;
            while (true)
            {
                if (sw.Elapsed.TotalMilliseconds >= BudgetMs) { paused = true; return null; }
                if (s.Cursor >= s.Order.Count && !NextTier(s)) break;
                // a batch: the next 12 tasks of the tier (the nearest remaining)
                Goal best = null; int bestPriority = int.MinValue;
                for (int b = 0; b < Batch && s.Cursor < s.Order.Count; b++, s.Cursor++)
                {
                    int i = s.Order[s.Cursor];
                    Goal g = s.Goals[i];
                    if (g == null || g.IsNullOrReleased() || g.transform.parent != s.Parent[i]) continue; // recycled elsewhere
                    if (ReservedForOther(g, labor, now)) continue;
                    if (FailedRecently(labor, g, now)) continue;
                    if (!g.IsValid()) continue;
                    if (g.HasOtherWorkerAssigned(labor)) PurgeGhosts(g, labor, now);
                    float time = 0f; bool unmapped = false;
                    if (!g.IsMatchFor(labor, errors, ref time, ref unmapped)) continue;
                    if (unmapped) continue;
                    int prio = g.PriorityFor(labor, ref time);
                    if (prio == int.MinValue) continue; // the game: out of reach (Knowledge.CanReach)
                    if (prio > bestPriority) { best = g; bestPriority = prio; }
                }
                if (best != null) { s.Started = false; return best; } // the next search starts from scratch
            }
            s.Exhausted = true; s.ExhaustedAt = now;
            return null;
        }

        // ------------------------------------------------------------------ one-tick wait (search not over)
        // The worker keeps the same decision open: a one-tick wait, then the selection is replayed (this prefix resumes the
        // search where it stopped). At most 40 times in a row, then "nothing to do".
        const int MaxWaits = 40;
        static readonly Dictionary<Labor, int> waits = new Dictionary<Labor, int>();
        static readonly Dictionary<Type, MethodInfo> selectOf = new Dictionary<Type, MethodInfo>();
        static readonly Func<Project, Labor, Var<Goal>, Node> Reselect = ReselectImpl;
        static readonly object[] reselectArgs = new object[2];
        static Node ReselectImpl(Project p, Labor l, Var<Goal> r)
        {
            MethodInfo m;
            Type t = p.GetType();
            if (!selectOf.TryGetValue(t, out m))
            {
                m = AccessTools.Method(t, "SelectBestGoal", new[] { typeof(Labor), typeof(Var<Goal>) });
                selectOf[t] = m;
            }
            // game method, so the prefixes (this one included) are replayed; argument array reused (read at the call)
            reselectArgs[0] = l; reselectArgs[1] = r;
            Labor before = reselecting;
            reselecting = l;
            try { return (Node)m.Invoke(p, reselectArgs); }
            finally { reselectArgs[0] = null; reselectArgs[1] = null; reselecting = before; }
        }

        // Worker whose decision is replayed after a one-tick wait (ReselectImpl): the only request that continues a
        // wait. Any other request is a new decision (previous wait interrupted, for example by a
        // player order): its wait counter restarts from zero.
        static Labor reselecting;
        internal static void NewDecision(Labor l) { if (l != reselecting) Waited(l); }
        internal static bool CanWait(Labor l)
        {
            int n;
            waits.TryGetValue(l, out n);
            if (n >= MaxWaits) { waits.Remove(l); return false; }
            waits[l] = n + 1;
            return true;
        }
        internal static void Waited(Labor l) { if (waits.Count > 0) waits.Remove(l); }
        internal static Node WaitAndReselect(Project p, Labor l, Var<Goal> r)
        {
            return Node.Sequence.Do(Node.WaitForTicks(1)).Do(Node.Do(Reselect, p, l, r)).ToNode;
        }

        // End of a search with no result, as in the game (GoalSelector.GoalIsRejected, which only answers "yes"):
        // the mods hooked on it react the same (Progression Rework: "I need a pickaxe" bubble).
        static FieldInfo fiSelector;
        static Func<GoalSelector, Labor, Goal, bool, bool> goalIsRejected; // private non-virtual method: direct delegate
        static bool rejectedLooked;
        internal static void NoGoalFound(Project p, Labor labor)
        {
            try
            {
                if (!rejectedLooked)
                {
                    rejectedLooked = true;
                    fiSelector = AccessTools.Field(typeof(Project), "goalSelector");
                    MethodInfo m = AccessTools.Method(typeof(GoalSelector), "GoalIsRejected", new[] { typeof(Labor), typeof(Goal), typeof(bool) });
                    if (m != null && m.ReturnType == typeof(bool))
                        goalIsRejected = (Func<GoalSelector, Labor, Goal, bool, bool>)Delegate.CreateDelegate(typeof(Func<GoalSelector, Labor, Goal, bool, bool>), m);
                }
                GoalSelector sel = fiSelector != null ? fiSelector.GetValue(p) as GoalSelector : null;
                if (sel != null && goalIsRejected != null) goalIsRejected(sel, labor, null, false);
            }
            catch { }
        }

        static long KeyOf(Pool pool, int i, bool carries)
        {
            byte kind = pool.Kind[i];
            long k = pool.Key[i];
            if (kind == 1 && !carries) k += 1073741823L;
            else if (kind == 2 && carries) k += 1073741823L;
            return k;
        }

        // ------------------------------------------------------------------ hook
        static int errorsCount;
        static readonly Stopwatch sw = new Stopwatch();
        static float lastPrune, lastStartedCheck;

        static bool Prefix(Project __instance, Labor labor, Var<Goal> result, ref Node __result, bool __runOriginal)
        {
            if (!__runOriginal) return false; // choice already made by another mod
            try
            {
                ConfigEntry<bool> on;
                if (!enabled.TryGetValue(__instance.GetType(), out on) || !on.Value) return true;
                if (labor == null || labor.IsNullOrReleased() || !UnityEngine.Networking.NetworkServer.active) return true;
                NewDecision(labor);
                float now = Time.time;
                sw.Reset(); sw.Start();
                Pool pool;
                if (!pools.TryGetValue(__instance, out pool)) pools[__instance] = pool = new Pool();
                // project list read again every 0.5 s (every 2 s beyond 2000 tasks: big quarries)
                float every = pool.Goals.Count > 2000 ? 2f : PoolRefresh;
                if (now - pool.RefreshedAt >= every || now < pool.RefreshedAt) Refresh(__instance, pool, now);
                Reservation old;
                if (byLabor.TryGetValue(labor, out old) && Alive(old, now)) failedPairs[PairKey(labor, old.Goal)] = now; // given but not started
                Release(labor); // he asks again: his old reservation no longer holds
                var errors = errorStoreRef(__instance);
                if (errors == null) { sw.Stop(); return true; } // project not ready yet: original game choice
                bool paused;
                Goal g = Choose(__instance, pool, labor, errors, now, out paused); // 1 ms budget counted from the start of the request
                sw.Stop();
                if (g != null)
                {
                    Waited(labor);
                    var r = new Reservation { Labor = labor, Goal = g, Time = now };
                    byLabor[labor] = r; byGoal[g] = r;
                    __instance.GoalMatchedSignal.Invoke(labor, g);
                    errors.Reset(labor);
                    __result = Node.Do(SetResult, result, g);
                    return false;
                }
                if (paused && CanWait(labor))
                {
                    __result = WaitAndReselect(__instance, labor, result); // the same decision continues at the next tick
                    return false;
                }
                Waited(labor);
                NoGoalFound(__instance, labor);
                __result = Node.FailWork<Exceptions.GoalUnavailable>(); // same answer as the game when it finds nothing
                return false;
            }
            catch (Exception e)
            {
                if (errorsCount++ < 5) BetterIAPlugin.Log.LogWarning("Task dispatch: error, original game choice for this request (" + e.Message + ")");
                return true;
            }
        }

        // Maintenance (vanished projects, dead reservations) and per-minute report.
        static readonly List<Project> deadProjects = new List<Project>();
        static readonly List<Labor> deadLabors = new List<Labor>();
        static readonly List<long> prunePairs = new List<long>();
        internal static void Tick(float now)
        {
            // task started: the reservation is released (a new request after the end is not a failure)
            if (byLabor.Count > 0 && (now - lastStartedCheck >= 0.2f || now < lastStartedCheck))
            {
                lastStartedCheck = now;
                deadLabors.Clear();
                foreach (var kv in byLabor) if (!Alive(kv.Value, now)) deadLabors.Add(kv.Key);
                foreach (var l in deadLabors) Release(l);
                deadLabors.Clear();
            }
            if (now - lastPrune >= 10f || now < lastPrune)
            {
                lastPrune = now;
                deadProjects.Clear();
                foreach (var kv in pools) if (kv.Key == null || kv.Key.IsNullOrReleased()) deadProjects.Add(kv.Key);
                foreach (var p in deadProjects) pools.Remove(p);
                deadLabors.Clear();
                foreach (var kv in byLabor) if (!Alive(kv.Value, now)) deadLabors.Add(kv.Key);
                foreach (var l in deadLabors) Release(l);
                deadLabors.Clear();
                prunePairs.Clear();
                foreach (var kv in searches)
                {
                    Search se = kv.Value;
                    if (se.Labor.IsNullOrReleased() || se.Project.IsNullOrReleased() || now < se.StartedAt || now - se.StartedAt > SearchMaxAge) prunePairs.Add(kv.Key);
                }
                foreach (var k in prunePairs) searches.Remove(k);
                prunePairs.Clear();
                foreach (var kv in waits) if (kv.Key.IsNullOrReleased()) deadLabors.Add(kv.Key);
                foreach (var l in deadLabors) waits.Remove(l);
                deadLabors.Clear();
                prunePairs.Clear();
                foreach (var kv in failedPairs) if (now - kv.Value > 5f || now < kv.Value) prunePairs.Add(kv.Key);
                foreach (var k in prunePairs) failedPairs.Remove(k);
                prunePairs.Clear();
            }
        }
    }
}
