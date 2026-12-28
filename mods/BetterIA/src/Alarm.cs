// Castle Story Fix - Alarm (BepInEx 5 + Harmony, .NET 3.5)
//
// When the alarm rings (call to arms), the game sends each worker to the rack with what it carries (blocks, planks,
// stones...) and only makes it drop it once arrived (ToolNode.GoEquipRackContent: RunToExactly then DropNode.Drop).
// Here, it drops its load where it is, right away, then runs to the rack: the same drop as the game's
// (DropNode.Drop), simply done before the trip instead of after.
// Equipped tools (pickaxe, axe, hammer) are not dropped: they are swapped at the rack for weapons, as in the game.
// Hook: ToolNode.GoEquipBestToolFromRack (only called by the alarm and the "gear up at the rack" order); only the
// alarm case (type Accessoire, the one of FindWeponAndRegroup) is touched.
// The order is built on the host: in multiplayer, the host decides, as for all the AI.
//
// Spread drops (1.16.0): dropping a load is costly (each object re-attached to the world container, network, vision),
// and every unit did it in the same tick. Each unit now waits for its turn on the spot before dropping then running:
// at most DropsPerFrame units and about BudgetMs ms of drops per frame (at least one unit per frame). Same sequence as
// before (drop then run), shifted by a few frames at most. Nothing is kept from one frame to the next except two
// counters: a unit that dies, gets another order or whose alarm is cancelled simply leaves the tree, blocking nothing.
using System;
using System.Diagnostics;
using Brix.Game.AI;
using Brix.Game.AI.Nodes;
using BepInEx.Configuration;
using HarmonyLib;
using Motus.Behavior;
using UnityEngine;

namespace CastleStoryFix
{
    public class AlarmModule : MonoBehaviour
    {
        internal static ConfigEntry<bool> DropNow;
        Harmony harmony;

        // Spreading: at most 8 units and ~3 ms of drops per frame (at least one unit per frame).
        const int DropsPerFrame = 8;
        const double BudgetMs = 3.0;
        static readonly Func<Labor, bool> turnDelegate = MyTurn;
        static readonly Action<Labor> endDelegate = EndDrop;
        static readonly Stopwatch timer = new Stopwatch();
        static readonly double msPerTick = 1000.0 / Stopwatch.Frequency;
        static int currentFrame = -1, frameDrops;
        static double frameMs;

        void Awake()
        {
            DropNow = ModSettings.Alarm;   // "Alarm" option (ModSettings.cs), also read by ProgressionRework
            try
            {
                harmony = new Harmony("castlestoryfix.betteria.alarme");
                harmony.Patch(AccessTools.Method(typeof(ToolNode), "GoEquipBestToolFromRack"),
                    postfix: new HarmonyMethod(typeof(AlarmModule), "FromRackPostfix"));
                BetterIAPlugin.Log.LogInfo("Alarm: immediate drop hooked");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogError("Alarm: hook not set, game behaviour kept\n" + e); }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        // Tested at each tick by the waiting unit: true = it is its turn (the drop follows right away, in the same tick).
        static bool MyTurn(Labor labor)
        {
            try
            {
                int f = Time.frameCount;
                if (f != currentFrame) { currentFrame = f; frameDrops = 0; frameMs = 0; }
                timer.Reset(); // stopped: EndDrop only counts the drop that follows a timed "yes"
                if (labor == null || labor.recepteur == null || labor.recepteur.IsEmpty()) return true; // nothing costly to drop
                if (frameDrops > 0 && (frameDrops >= DropsPerFrame || frameMs >= BudgetMs)) return false;
                frameDrops++;
                timer.Start();
                return true;
            }
            catch { return true; } // never block a unit
        }

        // Right after DropNode.Drop: drop time counted in the frame budget.
        static void EndDrop(Labor labor)
        {
            try
            {
                if (!timer.IsRunning) return;
                timer.Stop();
                double ms = timer.ElapsedTicks * msPerTick;
                frameMs += ms;
            }
            catch { }
        }

        static int errors;
        static void FromRackPostfix(Labor labor, Accessoire type, ref StaticNode __result)
        {
            try
            {
                if (!DropNow.Value || labor == null || type == null || type.GetType() != typeof(Accessoire)) return;
                if (labor.Occupation == null || labor.Occupation.CurrentOccupation != Occupation.Type.Builder) return; // already armed: nothing to do
                if (labor.recepteur == null || labor.recepteur.IsEmpty()) return;
                // wait for its turn (0 frames if the budget allows), drop, count, then the game tree
                __result = (StaticNode)Node.Sequence.Do(Node.WaitForCondition(turnDelegate, labor))
                    .Do(DropNode.Drop(labor)).Do(endDelegate, labor).Do(__result);
            }
            catch (Exception e) { if (errors++ < 3) BetterIAPlugin.Log.LogError("Alarm: error\n" + e); }
        }
    }
}
