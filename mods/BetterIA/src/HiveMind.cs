// Castle Story Fix - Better IA: construction Hive mind (BepInEx 5 + Harmony, .NET 3.5)
//
// A dispatcher per construction project replaces the game's "every man for himself" search:
//  - candidate blocks: those of the build site, validated, buildable (blueprint state), free (neither reserved nor taken by
//    another worker: one block = one piece = one worker), with no plant on them;
//  - game priority (BuildGoal.PriorityFor): lowest layer first, -100 above a hole, then the nearest;
//  - same conditions as the game's search for each worker: material findable (empty-handed) or carried, tool
//    to dig, access reached on foot (same walk as the game, see HiveMindWalk.cs), reach (Knowledge);
//  - global assignment with no duplicates (best pairs first), ~2 times per second, and immediate for a worker
//    arriving between two passes; the game's (and mods') IsMatchFor checks the block again when giving it;
//  - a worker carrying several pieces chains the next blocks of his load, which are kept for him;
//  - a refused block is given back to the others; 3 refusals in a row: the worker is left aside 5 s; a block whose task
//    just failed is not given right away to the same worker again;
//  - no search left to the game anymore (except "blocks to dig" setting off, or error); walk not finished:
//    the worker waits a tick, as during the game's search.
//
// Harmony hooks:
//  1. BuildProject.SelectBestGoal (prefix): block given, one-tick wait, or "nothing to do" (the game's answer).
//  2. BuildGoal.IsMatchFor (prefix): a block taken or reserved by another worker is refused.
// The diagnostic lines (why "nothing to do") are only computed if the Debug Tools AI probe is on.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Brix.Engine;
using Brix.Engine.Nature;
using Brix.External.Factories;
using Brix.Game.AI;
using Brix.Game.AI.KnowledgeSpace;
using Brix.Game.Components;
using Brix.Utils.Collections;
using HarmonyLib;
using Motus.Behavior;
using UnityEngine;

namespace CastleStoryFix
{
    public class HiveMindModule : MonoBehaviour
    {
        internal static ManualLogSource Log;

        // Settings (read live, adjustable from the Mods menu)
        internal static ConfigEntry<bool> Active, OneWorkerPerBlock, DispatchDigging;
        // fixed values (former settings "Fréquence", "Réservation d’un bloc", "Pause après un refus")
        internal const float RunInterval = 0.5f, ReservationLifetime = 1.5f, FailedCooldown = 5f;

        void Awake()
        {
            Log = BetterIAPlugin.Log;
            // a single "HiveMind" switch (ModSettings.cs) for the whole dispatch (former settings, all on)
            Active = OneWorkerPerBlock = DispatchDigging = ModSettings.HiveMind;
            CfgRename.Drop(BetterIAPlugin.Cfg, "Hive mind", "Fréquence", "Réservation d’un bloc", "Pause après un refus",
                "Fréquence de répartition", "Intervalle de répartition", "Durée de réservation d’un bloc", "Durée d’une réservation",
                "Pause après un bloc refusé", "Mise à l’écart après un refus");
            CfgRename.Drop(BetterIAPlugin.Cfg, "Ouvriers", "Distance de marche"); // former setting removed
            try
            {
                // the former separate Hive mind mod would run the dispatch twice
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("castlestoryfix.hivemind"))
                {
                    Log.LogWarning("Hive mind: the former separate \"Hive mind\" mod is installed; Better IA's stays off. Remove the old mod.");
                    return;
                }
                Dispatcher.InitReflection();
                var harmony = new Harmony("castlestoryfix.betteria.hivemind");
                WalkDistances.Init(harmony);
                harmony.Patch(AccessTools.Method(typeof(BuildProject), "SelectBestGoal", new[] { typeof(Labor), typeof(Var<Goal>) }),
                    prefix: new HarmonyMethod(typeof(HiveMindPatches), "SelectBestGoalPrefix"));
                harmony.Patch(AccessTools.Method(typeof(BuildGoal), "IsMatchFor"),
                    prefix: new HarmonyMethod(typeof(HiveMindPatches), "IsMatchForPrefix"));
                Log.LogInfo("Worker hive mind ready (" + (Active.Value ? "on" : "turned off in the settings") + ")");
            }
            catch (Exception e)
            {
                Log.LogError("Hive mind: initialization failed, the game keeps its original behaviour.\n" + e);
            }
        }

        void Update()
        {
            try { WalkDistances.Step(Time.time); } catch { }
        }
    }

    static class HiveMindPatches
    {
        static readonly Action<Var<Goal>, Goal> SetResult = SetResultImpl;
        static void SetResultImpl(Var<Goal> result, Goal goal) { ((AbstractVar<Goal>)result).Set(goal); }

        // Prefix of BuildProject.SelectBestGoal(Labor labor, Var<Goal> result).
        static bool SelectBestGoalPrefix(BuildProject __instance, Labor labor, Var<Goal> result, ref Node __result, bool __runOriginal)
        {
            if (!__runOriginal) return false; // another mod already decided
            try
            {
                if (!HiveMindModule.Active.Value || labor.IsNullOrReleased()) return true; // off: original choice
                TaskDispatch.NewDecision(labor); // wait interrupted: counter reset
                Dispatcher d = Dispatcher.For(__instance);
                if (d == null) return true;

                float now = Time.time;
                AIErrorsStore errors = d.ErrorStore;

                // Worker idling with a construction task of this project already pending (the current idle task
                // must finish first): he is given the same block again if it is still possible for him.
                BuildGoal pending = d.PendingBuildGoal(labor);
                if (pending != null && Matches(pending, labor, errors))
                {
                    d.KeptPending(labor);
                    TaskDispatch.Waited(labor);
                    __result = Node.Do(SetResult, result, (Goal)pending);
                    return false;
                }

                // he still carries pieces for blocks kept for him (rest of his placing): the next one right away,
                // without waiting for a new dispatch or a new walk
                BuildGoal next = d.NextInChain(labor, now, errors);
                if (next != null)
                {
                    TaskDispatch.Waited(labor);
                    __instance.GoalMatchedSignal.Invoke(labor, next);
                    if (errors != null) errors.Reset(labor);
                    d.Delivered(labor, next, now);
                    
                    __result = Node.Do(SetResult, result, (Goal)next);
                    return false;
                }

                if (d.ChainWaiting(labor) && TaskDispatch.CanWait(labor))
                {
                    // rest of his load waiting for the game (block just placed): one tick, then ask again
                    
                    __result = TaskDispatch.WaitAndReselect(__instance, labor, result);
                    return false;
                }

                BuildGoal goal = d.Excluded(labor, now) ? null : d.RequestFor(labor, now);
                if (goal == null && !d.Excluded(labor, now)) goal = d.TrySingle(labor, now, true);
                // the game (or another mod) refuses the proposed block: it is given back to the others, set aside 5 s for him,
                // and another one is searched; after 3 refusals in a row, the worker is left aside 5 s
                for (int attempt = 0; goal != null; attempt++)
                {
                    if (Matches(goal, labor, errors)) break;
                    d.ReservationFailed(labor, goal, now);
                    goal = attempt < 4 && !d.Excluded(labor, now) ? d.TrySingle(labor, now, false) : null;
                }
                if (goal == null)
                {
                    // walk not finished yet for him: he waits a tick and asks again, as during the game's search
                    if (d.WalkPending(labor) && TaskDispatch.CanWait(labor))
                    {
                        
                        __result = TaskDispatch.WaitAndReselect(__instance, labor, result);
                        return false;
                    }
                    TaskDispatch.Waited(labor);
                    // blocks to dig left to the game by the setting: someone has to find them
                    if (!HiveMindModule.DispatchDigging.Value) return true;
                    
                    d.AnsweredNothing(labor);
                    TaskDispatch.NoGoalFound(__instance, labor);
                    __result = Node.FailWork<Exceptions.GoalUnavailable>();
                    return false;
                }

                // Same follow-up as the game's normal path when a block is chosen.
                TaskDispatch.Waited(labor);
                __instance.GoalMatchedSignal.Invoke(labor, goal);
                if (errors != null) errors.Reset(labor);
                d.Delivered(labor, goal, now);
                __result = Node.Do(SetResult, result, (Goal)goal);
                return false;
            }
            catch (Exception e)
            {
                Dispatcher.ReportError(e);
                return true;
            }
        }

        static bool Matches(BuildGoal goal, Labor labor, AIErrorsStore errors)
        {
            float time = 0f;
            bool unmapped = false;
            return goal.IsMatchFor(labor, errors, ref time, ref unmapped) && !unmapped;
        }

        // Prefix of BuildGoal.IsMatchFor: refuses a block occupied or reserved by another worker.
        static bool IsMatchForPrefix(BuildGoal __instance, Labor labor, AIErrorsStore errorDestination, ref bool __result)
        {
            try
            {
                if (__instance.IsNullOrReleased() || labor.IsNullOrReleased()) return true;
                bool occupied = HiveMindModule.OneWorkerPerBlock.Value && Dispatcher.IsOccupiedByOther(__instance, labor);
                bool reserved = HiveMindModule.Active.Value && Dispatcher.IsReservedForOther(__instance, labor, Time.time);
                if (occupied || reserved)
                {
                    if (errorDestination != null)
                        errorDestination.AddDecisionError(SharedWorkException<Exceptions.GoalTooCrowded>.Get.Problem, labor);
                    
                    __result = false;
                    return false;
                }
            }
            catch (Exception e)
            {
                Dispatcher.ReportError(e);
            }
            return true;
        }
    }

    class Dispatcher
    {
        // Delays (seconds)
        const float RunInterval = HiveMindModule.RunInterval;                 // ~2 dispatches per second
        const float RunIntervalForNewcomer = 0.2f;                            // a worker without a reservation can restart earlier
        const float IdleBackoff = 1f;                                         // nothing to assign: slow down
        const float ReservationLifetime = HiveMindModule.ReservationLifetime; // an unused reservation expires
        const float DemandLifetime = 1f;                                      // a worker who asked nothing for 1 s no longer counts
        const float FailedPairLifetime = HiveMindModule.FailedCooldown;       // block refused for a worker: set aside

        // Reflection (private game members)
        static FieldInfo fiErrorStore, fiProviderOfProject, fiLayeredOfProvider, fiWorkers;
        static Func<BuildGoal, int> heightPriority;
        static Func<BuildGoal, bool> adjacentLower;
        static Func<BuildGoal, Labor, bool> canReachWithKnowledge; // Knowledge.CanReach, or rope bridge plank (and mods' hooks)

        static readonly Dictionary<BuildProject, Dispatcher> all = new Dictionary<BuildProject, Dispatcher>();
        static readonly Dictionary<BuildGoal, Reservation> reservedGoals = new Dictionary<BuildGoal, Reservation>();
        static float lastPrune;

        public static void InitReflection()
        {
            fiErrorStore = AccessTools.Field(typeof(Project), "errorStore");
            fiProviderOfProject = AccessTools.Field(typeof(BuildProject), "goals");
            fiLayeredOfProvider = AccessTools.Field(typeof(BuildGoalProvider), "goals");
            fiWorkers = AccessTools.Field(typeof(Goal), "workers");
            heightPriority = (Func<BuildGoal, int>)Delegate.CreateDelegate(typeof(Func<BuildGoal, int>),
                AccessTools.Method(typeof(BuildGoal), "HeightAdjustmentToPriority"));
            adjacentLower = (Func<BuildGoal, bool>)Delegate.CreateDelegate(typeof(Func<BuildGoal, bool>),
                AccessTools.Method(typeof(BuildGoal), "AdjacentLower"));
            MethodInfo mReach = AccessTools.Method(typeof(BuildGoal), "CanReachWithKnowledge", new[] { typeof(Labor) });
            if (mReach != null) canReachWithKnowledge = (Func<BuildGoal, Labor, bool>)Delegate.CreateDelegate(typeof(Func<BuildGoal, Labor, bool>), mReach);
            if (fiErrorStore == null || fiProviderOfProject == null || fiLayeredOfProvider == null || fiWorkers == null)
                throw new Exception("private game field not found");
        }

        // Fixed part of the game's priority for a block (layer, -100 if a hole below); kept 3 s per block (AdjacentLower is costly).
        sealed class ScoreEntry { public int Score; public float At; }
        static readonly Dictionary<BuildGoal, ScoreEntry> scoreCache = new Dictionary<BuildGoal, ScoreEntry>();
        internal static int StaticScoreOf(BuildGoal g, float now)
        {
            ScoreEntry e;
            if (scoreCache.TryGetValue(g, out e) && now - e.At < 3f && now >= e.At) return e.Score;
            if (e == null) { e = new ScoreEntry(); scoreCache[g] = e; }
            e.Score = heightPriority(g) * 10 + (adjacentLower(g) ? -100 : 0);
            e.At = now;
            return e.Score;
        }

        // ---------- Real occupation of a block ----------

        // The game registers a worker in Goal.workers when the task starts and only removes him
        // at the normal end of the task. A task cancelled before starting may leave a
        // "ghost" entry: so only live workers whose current or pending task really
        // comes from this block are counted.
        static bool TaskFrom(Task t, GameObject giver)
        {
            if (t == null) return false;
            GameObject g = t.Giver;
            return g != null && g == giver;
        }

        // Current OR pending task coming from this block (an idling worker keeps his current
        // idle task while the construction task waits).
        static bool HasTaskFrom(Labor w, BuildGoal goal)
        {
            GameObject go = goal.gameObject;
            return TaskFrom(w.CurrentTask, go) || TaskFrom(w.PendingTask, go);
        }

        static bool IsRealWorker(Labor w, BuildGoal goal)
        {
            return !w.IsNullOrReleased() && HasTaskFrom(w, goal);
        }

        // A block is placed with a single piece, by a single worker. A worker who already has a task for this block
        // (registered by the game, or given by the dispatcher and not registered yet) makes it occupied for the others,
        // even if the template accepts several workers. Otherwise two workers aim at the same access cell: one waits there
        // for his piece and blocks the other, who carries it.
        static readonly Dictionary<BuildGoal, Labor> givenTo = new Dictionary<BuildGoal, Labor>();
        public static bool IsOccupiedByOther(BuildGoal goal, Labor labor)
        {
            Labor holder;
            if (givenTo.TryGetValue(goal, out holder))
            {
                if (holder != labor && IsRealWorker(holder, goal)) return true;
                if (holder.IsNullOrReleased() || !HasTaskFrom(holder, goal)) givenTo.Remove(goal);
            }
            if (goal.AssignedWorkerCount() == 0) return false; // common case, no reflection
            var workers = fiWorkers.GetValue(goal) as List<Labor>;
            if (workers == null) return false;
            for (int i = 0; i < workers.Count; i++)
            {
                Labor w = workers[i];
                if (w != labor && IsRealWorker(w, goal)) return true;
            }
            return false;
        }

        static bool IsOccupied(BuildGoal goal)
        {
            return IsOccupiedByOther(goal, null);
        }

        // Task coming from a game goal (build, harvest, etc.). Idle tasks
        // (walk, sit) are plain orders with no goal.
        static bool IsGoalTask(Task t)
        {
            if (t == null) return false;
            GameObject g = t.Giver;
            return g != null && g.GetComponent<Goal>() != null;
        }

        // Worker available to receive a block: no task coming from a goal.
        static bool IsFree(Labor l)
        {
            return !l.IsNullOrReleased() && !IsGoalTask(l.CurrentTask) && !IsGoalTask(l.PendingTask);
        }

        public BuildGoal PendingBuildGoal(Labor labor)
        {
            Task t = labor.PendingTask;
            if (t == null || t.Giver == null) return null;
            BuildGoal g = t.Giver.GetComponent<BuildGoal>();
            if (g == null || g.IsNullOrReleased() || g.Provider != provider || !g.Commited) return null;
            Blueprint bp = g.Blueprint;
            if (bp == null) return null;
            PlacementFlags st = bp.State;
            if ((st & PlacementFlags.valid) == 0 || (st & PlacementFlags.buildable) == 0) return null;
            return g;
        }

        public void KeptPending(Labor labor)
        {
            demand.Remove(labor);
            Release(labor);
        }

        // ---------- Reservations ----------

        class Reservation
        {
            public Labor Labor;
            public BuildGoal Goal;
            public float Time;
            public bool Delivered; // already given to the worker: if he asks again, it did not work
            public bool Started;   // task started: the reservation is over for good (no resurrection after the task)
            public bool Chain;     // block kept for the rest of a worker's load (he carries what is needed)
            public int CandIdx = -1;
            public Dispatcher Owner;
        }

        const float ChainLifetime = 12f;
        static bool IsAlive(Reservation r, float now)
        {
            if (r.Chain)
            {
                // kept as long as he still carries something and no more than 12 s; over as soon as he does its task
                if (r.Started || now - r.Time > ChainLifetime || now < r.Time) return false;
                if (r.Goal.IsNullOrReleased() || r.Labor.IsNullOrReleased()) return false;
                if (r.Goal.Provider != r.Owner.provider || !r.Goal.Commited) return false;
                if (r.Labor.recepteur == null || r.Labor.recepteur.IsEmpty()) return false;
                if (HasTaskFrom(r.Labor, r.Goal)) { r.Started = true; return false; }
                return !IsOccupiedByOther(r.Goal, r.Labor);
            }
            if (r.Started || now - r.Time > ReservationLifetime) return false;
            if (r.Goal.IsNullOrReleased() || r.Labor.IsNullOrReleased()) return false;
            if (r.Goal.Provider != r.Owner.provider || !r.Goal.Commited) return false; // object recycled elsewhere
            if (HasTaskFrom(r.Labor, r.Goal)) { r.Started = true; return false; }   // task created: the game takes over
            if (!IsFree(r.Labor)) return false;                                       // the worker took other work
            if (IsOccupiedByOther(r.Goal, r.Labor)) return false;
            return true;
        }

        public static bool IsReservedForOther(BuildGoal goal, Labor labor, float now)
        {
            Reservation r;
            return reservedGoals.TryGetValue(goal, out r) && r.Labor != labor && IsAlive(r, now);
        }

        struct Candidate
        {
            public BuildGoal Goal;
            public int StaticScore; // height x10, -100 if a hole below (game rules)
            public Vector3 Position;
            public bool Anti;       // block to dig / destroy
            public Factory.AssetKey Key;
            public bool Taken;
        }

        readonly BuildProject project;
        readonly BuildGoalProvider provider;
        public readonly AIErrorsStore ErrorStore;
        static readonly StaticScoreCmp ByStaticScore = new StaticScoreCmp();
        sealed class StaticScoreCmp : IComparer<Candidate> { public int Compare(Candidate a, Candidate b) { return b.StaticScore.CompareTo(a.StaticScore); } }
        float lastRun = -1000f;
        float nextAllowedRun = -1000f;
        readonly Dictionary<Labor, float> demand = new Dictionary<Labor, float>();
        readonly Dictionary<Labor, Reservation> byLabor = new Dictionary<Labor, Reservation>();
        readonly Dictionary<long, float> failedPairs = new Dictionary<long, float>();
        readonly List<long> keyBuffer = new List<long>();

        // Reused buffers
        readonly List<Candidate> candidates = new List<Candidate>();
        Bounds zone; // build-site zone (all its blocks, plus 24 cells): limit of the walk, like the game
        readonly List<Labor> freeLabors = new List<Labor>();
        readonly List<Labor> laborBuffer = new List<Labor>();
        readonly Dictionary<Labor, LaborInfo> infos = new Dictionary<Labor, LaborInfo>();
        int[] bestIdx = new int[16], bestScore = new int[16];
        bool[] done = new bool[16];

        class LaborInfo
        {
            public readonly HashSet<Factory.AssetKey> Fetchables = new HashSet<Factory.AssetKey>();
            public readonly Dictionary<Factory.AssetKey, bool> MaterialOk = new Dictionary<Factory.AssetKey, bool>();
            public bool EmptyHanded, CanDig;
            public Vector3 Position;
            public float Now;
            public HashSet<GameObject> Walk;           // objects with an access cell reached on foot (null: no walk)
            public bool WalkAsked, WalkPending;
            public readonly Dictionary<Factory.AssetKey, float> NoMaterial = new Dictionary<Factory.AssetKey, float>(); // material not found for him
            public int Refusals;                       // refusals in a row by the game
            public float ExcludedUntil = -1000f;
            public BuildGoal LastGoal; public float LastGiven = -1000f;
            public readonly List<Reservation> Chain = new List<Reservation>(); // blocks kept for the rest of his load
            public bool ChainWait;
        }

        Dispatcher(BuildProject project, BuildGoalProvider provider, AIErrorsStore errorStore)
        {
            this.project = project;
            this.provider = provider;
            ErrorStore = errorStore;
        }

        public static Dispatcher For(BuildProject project)
        {
            Dispatcher d;
            if (all.TryGetValue(project, out d))
            {
                // project reused (object pool): error store recreated by the game, start from scratch
                if (d.ErrorStore == fiErrorStore.GetValue(project) as AIErrorsStore) return d;
                all.Remove(project);
            }
            var provider = fiProviderOfProject.GetValue(project) as BuildGoalProvider;
            if (provider == null) return null;
            d = new Dispatcher(project, provider, fiErrorStore.GetValue(project) as AIErrorsStore);
            all[project] = d;
            return d;
        }

        LaborInfo Info(Labor l)
        {
            LaborInfo info;
            if (!infos.TryGetValue(l, out info)) { info = new LaborInfo(); infos[l] = info; }
            return info;
        }

        public bool Excluded(Labor labor, float now)
        {
            LaborInfo info;
            return infos.TryGetValue(labor, out info) && now < info.ExcludedUntil && now >= info.ExcludedUntil - 10f;
        }

        public bool WalkPending(Labor labor)
        {
            LaborInfo info;
            return infos.TryGetValue(labor, out info) && info.WalkPending;
        }

        public bool ChainWaiting(Labor labor)
        {
            LaborInfo info;
            return infos.TryGetValue(labor, out info) && info.ChainWait;
        }

        static bool GraphUpdating()
        {
            var tp = Brix.Pathfinding.Test.TestPathfinding.Instance;
            return tp != null && (tp.DirtyVoxels.Count > 0 || tp.QueuedVoxels.Count > 0);
        }

        // ---------- Rest of the load ----------
        // A worker carrying several pieces (3 planks) gets a block for the first one; the next blocks he can
        // do with the rest of his load, the nearest to that block (6 cells at most, the same template), are kept for him:
        // the other workers do not aim at them, and he chains them without waiting for a dispatch or a walk.
        const float ChainRadius = 6f;
        void BuildChain(Labor labor, LaborInfo info, BuildGoal goal, float now)
        {
            ClearChain(info);
            if (goal.IsAnti || goal.AssetKey == null || labor.recepteur == null) return;
            int carried = labor.recepteur.StoredItems.Count;
            int extra = carried - 1; // one piece for this block
            if (extra <= 0 || candidates.Count == 0) return;
            Vector3 from = goal.transform.position;
            for (int k = 0; k < extra; k++)
            {
                // the kept blocks may not be reachable yet (the next one of a plank bridge only is once
                // the previous one is placed): access is checked when they are given
                int pick = -1; float bestD = ChainRadius * ChainRadius;
                for (int i = 0; i < candidates.Count; i++)
                {
                    Candidate c = candidates[i];
                    if (c.Taken || c.Anti || c.Goal == goal || c.Key != goal.AssetKey) continue;
                    float d = (c.Position - from).sqrMagnitude;
                    if (d > bestD) continue;
                    Reservation other;
                    if (reservedGoals.TryGetValue(c.Goal, out other) && IsAlive(other, now)) continue;
                    if (c.Goal.IsNullOrReleased() || (HiveMindModule.OneWorkerPerBlock.Value && IsOccupiedByOther(c.Goal, labor))) continue;
                    pick = i; bestD = d;
                }
                if (pick < 0) break;
                Candidate cc = candidates[pick]; cc.Taken = true; candidates[pick] = cc;
                var r = new Reservation { Labor = labor, Goal = cc.Goal, Time = now, Owner = this, Chain = true, CandIdx = pick };
                reservedGoals[cc.Goal] = r;
                info.Chain.Add(r);
                from = cc.Position; // the rest starts from the last kept block
            }
        }

        void ClearChain(LaborInfo info)
        {
            for (int i = 0; i < info.Chain.Count; i++)
            {
                Reservation r = info.Chain[i], cur;
                if (reservedGoals.TryGetValue(r.Goal, out cur) && cur == r) reservedGoals.Remove(r.Goal);
            }
            info.Chain.Clear();
        }

        // Next block of his load: the nearest to him that is reachable and accepted by the game (full check).
        // Blocks not reachable yet stay kept (the next one of a bridge opens when the previous one is placed).
        static readonly List<Reservation> chainTmp = new List<Reservation>();
        sealed class ByDistanceFrom : IComparer<Reservation>
        {
            public Vector3 From;
            public int Compare(Reservation x, Reservation y)
            {
                return (x.Goal.transform.position - From).sqrMagnitude.CompareTo((y.Goal.transform.position - From).sqrMagnitude);
            }
        }
        static readonly ByDistanceFrom chainCmp = new ByDistanceFrom();
        public BuildGoal NextInChain(Labor labor, float now, AIErrorsStore errors)
        {
            LaborInfo info;
            if (!infos.TryGetValue(labor, out info) || info.Chain.Count == 0) return null;
            info.ChainWait = false;
            if (labor.recepteur == null || labor.recepteur.IsEmpty()) { ClearChain(info); return null; }
            Vector3 lp = labor.transform.position;
            // the live ones, nearest to farthest
            chainTmp.Clear();
            for (int i = 0; i < info.Chain.Count; i++) if (IsAlive(info.Chain[i], now)) chainTmp.Add(info.Chain[i]);
            if (chainTmp.Count == 0) { ClearChain(info); return null; }
            chainCmp.From = lp;
            chainTmp.Sort(chainCmp); // reused comparer: no closure on every call
            bool waitingAccess = false;
            BuildGoal chosen = null; Reservation chosenR = null;
            // walking access from where he is (redone if his last placing changed the terrain); not ready yet: he waits
            HashSet<GameObject> walk = null;
            if (WalkDistances.Available && !WalkDistances.TryGet(labor, zone, now, out walk))
            {
                chainTmp.Clear();
                info.ChainWait = true;
                return null;
            }
            for (int i = 0; i < chainTmp.Count && chosen == null; i++)
            {
                Reservation r = chainTmp[i];
                if (walk != null && !walk.Contains(r.Goal.gameObject)) { waitingAccess = true; continue; } // not open yet: kept
                float time = 0f; bool unmapped = false;
                if (r.Goal.IsMatchFor(labor, errors, ref time, ref unmapped) && !unmapped) { chosen = r.Goal; chosenR = r; break; }
                if (GraphUpdating()) { waitingAccess = true; continue; } // the game has not taken his last placing into account yet
                // refused for good: given back
                failedPairs[PairKey(labor, r.Goal)] = now;
                info.Chain.Remove(r);
                Reservation cur;
                if (reservedGoals.TryGetValue(r.Goal, out cur) && cur == r) reservedGoals.Remove(r.Goal);
                if (r.CandIdx >= 0 && r.CandIdx < candidates.Count && candidates[r.CandIdx].Goal == r.Goal)
                {
                    Candidate c = candidates[r.CandIdx]; c.Taken = false; candidates[r.CandIdx] = c;
                }
            }
            chainTmp.Clear();
            if (chosen != null)
            {
                info.Chain.Remove(chosenR);
                Reservation cur;
                if (reservedGoals.TryGetValue(chosen, out cur) && cur == chosenR) reservedGoals.Remove(chosen);
                Reserve(labor, chosen, now, chosenR.CandIdx); // his normal reservation until the task starts
                demand.Remove(labor);
                return chosen;
            }
            // only blocks not open yet: he waits for the game to take his last placing into account (a few ticks)
            if (waitingAccess && GraphUpdating()) info.ChainWait = true;
            return null;
        }

        // "nothing to do" answered: he no longer counts among the requesters (no block reserved for a worker gone idling)
        public void AnsweredNothing(Labor labor) { demand.Remove(labor); }

        // Called when a worker asks this project for work.
        public BuildGoal RequestFor(Labor labor, float now)
        {
            demand[labor] = now;
            PruneGlobal(now);
            // he asks again right after receiving a block, which is still there: his task failed (path not found, cell
            // occupied...). This block is set aside for him, instead of giving it to him again in a loop.
            LaborInfo li;
            if (infos.TryGetValue(labor, out li) && li.LastGoal != null)
            {
                BuildGoal lg = li.LastGoal;
                li.LastGoal = null;
                if (now - li.LastGiven < 20f && now >= li.LastGiven && !lg.IsNullOrReleased() && lg.Commited && lg.Provider == provider)
                    failedPairs[PairKey(labor, lg)] = now;
            }

            Reservation r;
            bool has = byLabor.TryGetValue(labor, out r) && IsAlive(r, now);
            if (has && r.Delivered)
            {
                // The worker already received this block and asks again without starting the task:
                // do not insist on this block (avoids a loop).
                ReservationFailed(labor, r.Goal, now);
                has = false;
            }
            if (now >= nextAllowedRun && (now - lastRun >= RunInterval || (!has && now - lastRun >= RunIntervalForNewcomer)))
            {
                Run(now);
                has = byLabor.TryGetValue(labor, out r) && IsAlive(r, now);
            }
            return has ? r.Goal : null;
        }

        // Worker not examined by the last pass (arrived in between): his best block among the last pass's list
        // (rebuilt if it is more than half a second old), without waiting for the next pass.
        readonly HashSet<Labor> nothingFound = new HashSet<Labor>(); // nothing possible for him in the current list
        float candidatesAt = -1000f;
        public BuildGoal TrySingle(Labor labor, float now, bool refill)
        {
            try
            {
                Knowledge knowledge = Knowledge.Instance;
                if (knowledge == null) return null;
                if (now - candidatesAt > RunInterval || now < candidatesAt) BuildCandidates(now);
                else if (nothingFound.Contains(labor)) return null; // already examined on this list, with nothing possible for him
                if (candidates.Count == 0) return null;
                LaborInfo info;
                if (refill || !infos.TryGetValue(labor, out info) || info.Now != now) FillInfo(labor, knowledge, now);
                int idx, score;
                FindBest(labor, knowledge, out idx, out score);
                if (idx < 0) { if (!WalkPending(labor)) nothingFound.Add(labor); return null; }
                Candidate c = candidates[idx];
                c.Taken = true;
                candidates[idx] = c;
                Reserve(labor, c.Goal, now, idx);
                return c.Goal;
            }
            catch (Exception e)
            {
                ReportError(e);
                return null;
            }
        }

        public void Delivered(Labor labor, BuildGoal goal, float now)
        {
            Reservation r;
            if (byLabor.TryGetValue(labor, out r)) { r.Time = now; r.Delivered = true; } // keeps the block until the task starts
            demand.Remove(labor); // he has work: he no longer counts among the requesters
            givenTo[goal] = labor;
            LaborInfo info = Info(labor);
            info.Refusals = 0;
            info.LastGoal = goal; info.LastGiven = now;
            if (info.Chain.Count == 0) { try { BuildChain(labor, info, goal, now); } catch (Exception e) { ReportError(e); } } // otherwise the rest already kept goes on
        }

        const float NoMaterialFor = 3f;
        public void ReservationFailed(Labor labor, BuildGoal goal, float now)
        {
            failedPairs[PairKey(labor, goal)] = now;
            // the block is given back to the other workers (it was only refused for him)
            Reservation res;
            if (byLabor.TryGetValue(labor, out res) && res.Goal == goal && res.CandIdx >= 0 && res.CandIdx < candidates.Count && candidates[res.CandIdx].Goal == goal)
            {
                Candidate c = candidates[res.CandIdx]; c.Taken = false; candidates[res.CandIdx] = c;
            }
            LaborInfo li = Info(labor);
            if (++li.Refusals >= 3) { li.Refusals = 0; li.ExcludedUntil = now + 5f; demand.Remove(labor); }
            // refused for lack of free material for him (already taken by others): all blocks of this material are set aside
            // 3 s for him, instead of trying the identical neighbouring blocks one by one
            try
            {
                if (!goal.IsAnti && goal.AssetKey != null && labor.recepteur.IsEmpty())
                {
                    GameObject o = labor.Find(goal.recepteur);
                    if (!labor.recepteur.HasRoomFor(o))
                    {
                        li.NoMaterial[goal.AssetKey] = now;
                    }
                }
            }
            catch { }
            Release(labor);
        }

        void Release(Labor labor)
        {
            Reservation r;
            if (!byLabor.TryGetValue(labor, out r)) return;
            byLabor.Remove(labor);
            Reservation g;
            if (reservedGoals.TryGetValue(r.Goal, out g) && g == r) reservedGoals.Remove(r.Goal);
        }

        void Reserve(Labor labor, BuildGoal goal, float now, int candIdx)
        {
            Release(labor);
            var r = new Reservation { Labor = labor, Goal = goal, Time = now, Owner = this, CandIdx = candIdx };
            byLabor[labor] = r;
            reservedGoals[goal] = r;
        }

        static long PairKey(Labor l, BuildGoal g)
        {
            return ((long)l.GetInstanceID() << 32) ^ (uint)g.GetInstanceID();
        }

        // ---------- Dispatch ----------

        void Run(float now)
        {
            lastRun = now;
            try
            {
                RunCore(now);
            }
            catch (Exception e)
            {
                ReportError(e);
            }
        }

        int RunCore(float now)
        {
            // 1. Cleanup: stale requests or busy workers, dead reservations, blocks set aside.
            laborBuffer.Clear();
            foreach (var kv in demand)
                if (now - kv.Value > DemandLifetime || !IsFree(kv.Key)) laborBuffer.Add(kv.Key);
            foreach (var l in laborBuffer) demand.Remove(l);
            laborBuffer.Clear();
            foreach (var kv in byLabor)
                if (!IsAlive(kv.Value, now)) laborBuffer.Add(kv.Key);
            foreach (var l in laborBuffer) Release(l);
            laborBuffer.Clear();
            keyBuffer.Clear();
            foreach (var kv in failedPairs)
                if (now - kv.Value > FailedPairLifetime) keyBuffer.Add(kv.Key);
            foreach (var k in keyBuffer) failedPairs.Remove(k);
            keyBuffer.Clear();

            // 2. Free workers: asked recently, are free, have no reservation.
            freeLabors.Clear();
            foreach (var kv in demand)
                if (!byLabor.ContainsKey(kv.Key) && !Excluded(kv.Key, now)) freeLabors.Add(kv.Key);
            Knowledge knowledge = Knowledge.Instance;
            if (freeLabors.Count == 0 || knowledge == null) return 0;

            // 3. Free blocks, with their fixed score (game priority rules, without the distance).
            BuildCandidates(now);
            if (candidates.Count == 0) { nextAllowedRun = now + IdleBackoff; return 0; }

            // 4. Info per worker: position, empty-handed or not, reachable materials, can dig.
            foreach (var l in freeLabors) FillInfo(l, knowledge, now);

            // 5. Global greedy assignment: the best worker/block pair first, no duplicates.
            int n = freeLabors.Count;
            if (bestIdx.Length < n) { bestIdx = new int[n * 2]; bestScore = new int[n * 2]; done = new bool[n * 2]; }
            for (int i = 0; i < n; i++)
            {
                done[i] = false;
                FindBest(freeLabors[i], knowledge, out bestIdx[i], out bestScore[i]);
            }

            int assigned = 0;
            while (true)
            {
                int pick = -1;
                for (int i = 0; i < n; i++)
                    if (!done[i] && bestIdx[i] >= 0 && (pick < 0 || bestScore[i] > bestScore[pick])) pick = i;
                if (pick < 0) break;

                int gi = bestIdx[pick];
                Candidate c = candidates[gi];
                c.Taken = true;
                candidates[gi] = c;
                Reserve(freeLabors[pick], c.Goal, now, gi);
                done[pick] = true;
                assigned++;

                for (int i = 0; i < n; i++)
                    if (!done[i] && bestIdx[i] == gi) FindBest(freeLabors[i], knowledge, out bestIdx[i], out bestScore[i]);
            }

            // Cleanup of the info of workers who no longer ask.
            if (infos.Count > 2 * n + 16)
            {
                laborBuffer.Clear();
                foreach (var l in infos.Keys) if (!demand.ContainsKey(l)) laborBuffer.Add(l);
                foreach (var l in laborBuffer) infos.Remove(l);
                laborBuffer.Clear();
            }

            for (int i = 0; i < n; i++) if (!done[i] && !WalkPending(freeLabors[i])) nothingFound.Add(freeLabors[i]);
            if (assigned == 0) nextAllowedRun = now + IdleBackoff; // nobody can take anything: slow down
            return assigned;
        }

        void BuildCandidates(float now)
        {
            candidatesAt = now;
            nothingFound.Clear();
            candidates.Clear();
            var layered = fiLayeredOfProvider.GetValue(provider) as LayeredGoals;
            if (layered == null) return;
            foreach (BuildGoal g in layered.All())
            {
                try
                {
                    if (g.IsNullOrReleased() || !g.Commited || g.Provider != provider) continue;
                    if (g.IsAnti && !HiveMindModule.DispatchDigging.Value) continue; // left to the original game choice
                    
                    Reservation r;
                    if (reservedGoals.TryGetValue(g, out r) && IsAlive(r, now)) continue;
                    Blueprint bp = g.Blueprint;
                    if (bp == null) continue;
                    PlacementFlags st = bp.State;
                    if ((st & PlacementFlags.valid) == 0 || (st & PlacementFlags.buildable) == 0) continue;
                    if (HiveMindModule.OneWorkerPerBlock.Value && IsOccupied(g)) continue;
                    Vector3 pos = g.transform.position;
                    if (NatureRegistry.HasNatureBlockerAt(XYZ.FromVector3(pos))) continue; // tree, etc.: refused by the game
                    candidates.Add(new Candidate
                    {
                        Goal = g,
                        StaticScore = StaticScoreOf(g, now),
                        Position = pos,
                        Anti = g.IsAnti,
                        Key = g.AssetKey
                    });
                }
                catch (Exception e)
                {
                    ReportError(e);
                }
            }
            candidates.Sort(ByStaticScore);
            if (candidates.Count > 0)
            {
                Bounds z = new Bounds(candidates[0].Position, Vector3.zero);
                for (int i = 1; i < candidates.Count; i++) z.Encapsulate(candidates[i].Position);
                z.Expand(48f); // 24 cells on each side
                zone = z;
            }
        }

        void FillInfo(Labor l, Knowledge knowledge, float now)
        {
            LaborInfo info;
            if (!infos.TryGetValue(l, out info)) { info = new LaborInfo(); infos[l] = info; }
            info.Fetchables.Clear();
            info.MaterialOk.Clear();
            info.Position = l.transform.position;
            info.EmptyHanded = l.recepteur.IsEmpty();
            if (info.EmptyHanded) knowledge.UniqueResourcesReacheableFrom(l.gameObject, info.Fetchables);
            Profession prof = l.Profession;
            info.CanDig = prof != null && prof.CanBreakVoxels();
            info.Now = now;
            info.Walk = null; info.WalkAsked = false; info.WalkPending = false;
        }

        // Best free block for a worker. Candidates are sorted by decreasing fixed score,
        // and final score = fixed score - distance <= fixed score: stop as soon as no better is possible.
        void FindBest(Labor labor, Knowledge knowledge, out int bestIndex, out int best)
        {
            bestIndex = -1;
            best = int.MinValue;
            LaborInfo info;
            if (!infos.TryGetValue(labor, out info)) return;
            try
            {
                // walk only if there is at least one block he could do (material, tool); otherwise nothing to do
                if (WalkDistances.Available && !info.WalkAsked)
                {
                    bool any = false;
                    for (int i = 0; i < candidates.Count && !any; i++) if (!candidates[i].Taken && CheapEligible(labor, info, candidates[i])) any = true;
                    if (!any) return;
                    info.WalkAsked = true;
                    info.WalkPending = true;
                }
                if (info.WalkPending)
                {
                    HashSet<GameObject> w;
                    if (WalkDistances.TryGet(labor, zone, info.Now, out w)) { info.Walk = w; info.WalkPending = false; }
                    else if (!WalkDistances.Available) info.WalkPending = false;
                    else return;
                }
                for (int i = 0; i < candidates.Count; i++)
                {
                    Candidate c = candidates[i];
                    if (bestIndex >= 0 && c.StaticScore <= best) break;
                    if (c.Taken) continue;
                    int score = c.StaticScore - (int)Vector3.Distance(info.Position, c.Position); // like the game's priority
                    if (bestIndex >= 0 && score <= best) continue;
                    if (!Eligible(labor, info, c, knowledge)) continue;
                    best = score;
                    bestIndex = i;
                }
            }
            catch (Exception e)
            {
                ReportError(e);
                bestIndex = -1;
            }
        }

        // Conditions without a walk (material, tool, recent refusals), the cheapest first.
        bool CheapEligible(Labor labor, LaborInfo info, Candidate c)
        {
            if (failedPairs.Count > 0 && failedPairs.ContainsKey(PairKey(labor, c.Goal))) return false;
            if (c.Anti)
            {
                if (!info.CanDig) return false;
                if (c.Goal.HasOtherWorkerAssigned(labor)) return false; // like the game: another worker registered on this block to dig
                return true;
            }
            if (info.EmptyHanded)
            {
                float t;
                if (c.Key != null && info.NoMaterial.Count > 0 && info.NoMaterial.TryGetValue(c.Key, out t) && info.Now - t < NoMaterialFor && info.Now >= t) return false;
                bool ok;
                if (c.Key == null || !info.MaterialOk.TryGetValue(c.Key, out ok))
                {
                    ok = c.Goal.recepteur.HasBaseCapacityForOneOf(info.Fetchables);
                    if (c.Key != null) info.MaterialOk[c.Key] = ok;
                }
                return ok;
            }
            return labor.recepteur.FirstThatFitsIn(c.Goal.recepteur) != null;
        }

        // Same conditions as the game's search (BuildGoalFinder / IsMatchFor). The game's IsMatchFor redoes the
        // full check when the block is given.
        bool Eligible(Labor labor, LaborInfo info, Candidate c, Knowledge knowledge)
        {
            if (c.Goal == null || c.Goal.IsNullOrReleased()) return false; // block finished or removed since the candidate list
            if (!CheapEligible(labor, info, c)) return false;
            // like the game's search: only blocks with an access point reached on foot from him
            if (info.Walk != null && !info.Walk.Contains(c.Goal.gameObject)) return false;
            return canReachWithKnowledge != null ? canReachWithKnowledge(c.Goal, labor) : knowledge.CanReach(labor, c.Goal, -1);
        }

        // ---------- Global maintenance ----------

        // Vanished workers (dead, recycled): their info, requests and blocks set aside do not stay in memory.
        void PurgeLabors(float now)
        {
            laborBuffer.Clear();
            foreach (var kv in infos) if (kv.Key.IsNullOrReleased()) laborBuffer.Add(kv.Key);
            foreach (var l in laborBuffer) { ClearChain(infos[l]); infos.Remove(l); demand.Remove(l); Release(l); }
            laborBuffer.Clear();
            keyBuffer.Clear();
            foreach (var kv in failedPairs) if (now - kv.Value > FailedPairLifetime || now < kv.Value) keyBuffer.Add(kv.Key);
            foreach (var k in keyBuffer) failedPairs.Remove(k);
            keyBuffer.Clear();
        }

        static readonly List<BuildProject> deadProjectsBuffer = new List<BuildProject>();
        static readonly List<BuildGoal> deadGoalsBuffer = new List<BuildGoal>();
        static void PruneGlobal(float now)
        {
            if (now - lastPrune < 10f && now >= lastPrune) return;
            lastPrune = now;
            List<BuildProject> deadProjects = deadProjectsBuffer; // reused lists (emptied after use)
            deadProjects.Clear();
            foreach (var kv in all) if (kv.Key.IsNullOrReleased()) deadProjects.Add(kv.Key);
            foreach (var p in deadProjects) all.Remove(p);
            deadProjects.Clear();
            List<BuildGoal> deadGoals = deadGoalsBuffer;
            deadGoals.Clear();
            foreach (var kv in reservedGoals)
            {
                bool dead;
                try { dead = kv.Value.Owner.project.IsNullOrReleased() || !IsAlive(kv.Value, now); }
                catch { dead = true; }
                if (dead) deadGoals.Add(kv.Key);
            }
            foreach (var g in deadGoals)
            {
                Reservation r = reservedGoals[g];
                reservedGoals.Remove(g);
                Reservation rl;
                if (r.Owner.byLabor.TryGetValue(r.Labor, out rl) && rl == r) r.Owner.byLabor.Remove(r.Labor);
            }
            deadGoals.Clear();
            foreach (var kv in scoreCache) if (kv.Key.IsNullOrReleased() || now - kv.Value.At > 30f || now < kv.Value.At) deadGoals.Add(kv.Key);
            foreach (var g in deadGoals) scoreCache.Remove(g);
            deadGoals.Clear();
            WalkDistances.Prune(now);
            foreach (var kv in givenTo) if (kv.Key.IsNullOrReleased() || kv.Value.IsNullOrReleased() || !HasTaskFrom(kv.Value, kv.Key)) deadGoals.Add(kv.Key);
            foreach (var g in deadGoals) givenTo.Remove(g);
            deadGoals.Clear();
            foreach (var kv in all) kv.Value.PurgeLabors(now);
        }

        static int errorsLogged; static float errorsSince;
        public static void ReportError(Exception e)
        {
            float now = Time.realtimeSinceStartup;
            if (now - errorsSince >= 60f || now < errorsSince) { errorsSince = now; errorsLogged = 0; } // 5 errors per minute at most
            if (errorsLogged++ < 5) HiveMindModule.Log.LogError("Hive mind: error (the game takes back its usual choice for this decision)\n" + e);
        }

    }
}
