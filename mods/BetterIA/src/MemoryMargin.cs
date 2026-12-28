// Castle Story Fix - Better IA : free memory margin during a game (1.41.0, Performance)
//
// The game's garbage collector (Boehm, Mono 2.0) never gives memory back to the system and grows its heap in steps when
// an allocation finds no free room. Right after the game's load, the heap is close to full; the first minutes of play
// then alternate small heap growths and collections. Here, once the game is ready, the heap is grown in advance up to
// a chosen amount of FREE room (the "margin"), so later allocations find room without forcing those steps.
// How: right after a garbage collection (the game's or ours, detected by GcPauseModule, which already watches the
// collection count every frame: no extra per-frame cost), if the free room of the heap (committed - in use) is below
// the margin, ordinary managed byte arrays of 16 MB are allocated one at a time, a quarter of a second apart, and
// dropped at once: each one makes the heap grow by its size, and the next collection frees them all, leaving the room.
// Nothing is written in mono.dll (unlike fast loading's suspension, GcPause.cs).
// Safeguards:
//  - never during a load or the fast-loading suspension, nor in the first 10 s of play, nor around a save (5 s);
//  - stops at once if a collection happens meanwhile (the room is then measured again at the next one), at a scene
//    change, or when the game stops being ready;
//  - committed heap never pushed beyond 2200 MB by this module: the out-of-memory crash of 28/12/2026 happened with a
//    committed heap of ~2.4 GB (heap still growing), the crash of 27/12/2026 at 2.77 GB;
//  - the dropped arrays are not counted by the safety-net collection (GcPause: "more than 600 MB taken");
//  - at most one fill every 2 minutes.
// Margin: -1 = automatic from the PC's RAM (8 GB and less: 0; 12 GB: 128 MB; 16 GB: 192 MB; 24 GB and more: 256 MB),
// 0 = off, otherwise MB (at most 512).
// Effect measured in game: every 5 minutes of play, a line gives the collections of the period (by the game / wanted
// by the mod) and the committed heap, to compare with the margin on and off.
// Idea of growing the heap ahead of time: also used by the "Performance" mod of Castle Story Rework (KiwiSavage, MIT);
// this implementation is our own.
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace CastleStoryFix
{
    internal static class MemoryMargin
    {
        [DllImport("mono.dll")]
        static extern long mono_gc_get_heap_size(); // committed heap size

        const long Chunk = 16L << 20;
        const long CeilingMb = 2200;
        const float SliceEvery = 0.25f, AfterReadyS = 10f, AfterSaveS = 5f, RefillEveryS = 120f, ReportEveryS = 300f;

        static bool heapOk = true;
        static bool filling;
        static long toDo, done;
        static int fillGc;
        static float nextSlice, fillStart, lastFill = -1000f;
        static float readyAt = -1f, lastSaveAt = -1000f;
        static long committedBefore;
        static int sceneCount;
        static int fillScene;
        static string lastWhy = "";

        // garbage left by the fill, not counted by the safety net until the next collection
        internal static long Garbage;

        // collections per period (report)
        static float periodStart = -1f;
        static int periodGc, periodWanted;
        internal static int Wanted; // full collections asked by the mod (GcPause.FullCollect)

        static long Committed()
        {
            if (!heapOk) return -1;
            try { return mono_gc_get_heap_size(); } catch { heapOk = false; return -1; }
        }

        static int MarginMb()
        {
            int v;
            try { v = ModSettings.MemoryMargin.Value; } catch { return 0; }
            if (v >= 0) return Math.Min(v, 512);
            int ram = SystemInfo.systemMemorySize; // MB
            if (ram >= 24000) return 256;
            if (ram >= 15000) return 192;
            if (ram >= 11000) return 128;
            return 0;
        }

        internal static void SceneChanged()
        {
            sceneCount++;
            readyAt = -1f;
            periodStart = -1f;
            if (filling) Stop("scene change");
            Garbage = 0;
        }

        internal static void SaveSeen() { lastSaveAt = Time.realtimeSinceStartup; if (filling) Stop("save"); }

        // GcPause.CalmUpdate, every frame while the game is ready and collections are not suspended
        internal static void Tick(bool collected, long afterCollection)
        {
            float now = Time.realtimeSinceStartup;
            if (readyAt < 0f) { readyAt = now; periodStart = now; periodGc = GC.CollectionCount(0); periodWanted = Wanted; }
            if (collected)
            {
                Garbage = 0;
                if (filling) Stop("a collection happened");
                else TryStart(now, afterCollection);
            }
            if (filling && now >= nextSlice) Slice(now);
            if (periodStart >= 0f && now - periodStart >= ReportEveryS) Report(now);
        }

        internal static void NotReady() { if (filling) Stop("game not ready"); readyAt = -1f; }

        static void TryStart(float now, long used)
        {
            if (now - readyAt < AfterReadyS || now - lastSaveAt < AfterSaveS || now - lastFill < RefillEveryS) return;
            int margin = MarginMb();
            if (margin <= 0) return;
            long committed = Committed();
            if (committed <= 0) return;
            long free = committed - used;
            long want = ((long)margin << 20) - free;
            long room = (CeilingMb << 20) - committed;
            if (want > room) { want = room; lastWhy = ", limited by the 2200 MB ceiling"; } else lastWhy = "";
            if (want < 2 * Chunk) return;
            filling = true; toDo = want; done = 0; fillGc = GC.CollectionCount(0);
            fillStart = nextSlice = now; lastFill = now; committedBefore = committed; fillScene = sceneCount;
            Slice(now); // 1.41.0 (review): all blocks in this same frame, right after the collection, while the
                        // finalizer counter of Boehm has just been reset: a block added seconds later could itself
                        // trigger a full collection (more than 500 finalizable objects since the last one).
        }

        static void Slice(float now)
        {
            if (GC.CollectionCount(0) != fillGc) { Stop("a collection happened"); return; }
            if (fillScene != sceneCount || now - lastSaveAt < AfterSaveS) { Stop("interrupted"); return; }
            while (done < toDo)
            {
                if (GC.CollectionCount(0) != fillGc) { Stop("a collection happened"); return; }
                if (Committed() + Chunk > (CeilingMb << 20)) { lastWhy = ", stopped at the 2200 MB ceiling"; Stop("ceiling"); return; }
                try
                {
                    byte[] b = new byte[Chunk]; // dropped at once: the heap grew by its size, the next collection frees it
                    if (b.Length == 0) return;
                }
                catch (OutOfMemoryException) { Stop("no memory"); return; }
                done += Chunk; Garbage += Chunk;
            }
            Stop("done");
        }

        static void Stop(string why)
        {
            if (!filling) return;
            filling = false;
            long after = Committed();
            BetterIAPlugin.Log.LogInfo("Memory margin (" + why + "): committed heap " + (committedBefore >> 20) + " -> "
                + (after >> 20) + " MB, " + (done >> 20) + " of " + (toDo >> 20) + " MB added in "
                + (Time.realtimeSinceStartup - fillStart).ToString("0.0") + " s (target " + MarginMb() + " MB free" + lastWhy + ")");
        }

        static void Report(float now)
        {
            int gc = GC.CollectionCount(0) - periodGc, wanted = Wanted - periodWanted;
            long c = Committed();
            BetterIAPlugin.Log.LogInfo("Memory: " + gc + " collection(s) in the last " + ((now - periodStart) / 60f).ToString("0")
                + " min (" + Math.Max(0, gc - wanted) + " by the game, " + wanted + " wanted by the mod), margin "
                + MarginMb() + " MB, committed heap " + (c >> 20) + " MB, in use " + (GC.GetTotalMemory(false) >> 20) + " MB");
            periodStart = now; periodGc = GC.CollectionCount(0); periodWanted = Wanted;
        }
    }
}
