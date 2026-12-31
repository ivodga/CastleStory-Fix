// Castle Story Fix - Fast loading (part of the Better IA mod)
//
// While a world is loading, the game's garbage collector (Boehm, Mono 2.0) triggers at every
// heap growth (in steps of 16 MB) while almost everything created stays in use:
// each collection walks ~1.5-2 GB and costs ~1.2 s, and a load has dozens of them.
// This module suspends collections (the Mono engine's GC_dont_gc variable) from the start of loading
// until the game is ready, with safeguards: memory ceiling, maximum duration.
// The address is only used if the mono.dll code matches the known version exactly.
//
// Same thing at game launch: between startup and the main menu, memory goes from 75 to ~650 MB and
// the game does about forty small collections (measured: 39 in 30 s, in frames totalling 4.7 s).
// Collections are suspended from startup until 3 s after the main menu appears (60 s at most, and
// one wanted collection every 1000 MB), then a single collection is done.
//
// Memory around saves (1.18.0, after a mono_gc_out_of_memory crash shortly after an auto save):
//  - right before a save is written (Asset_Map.Disk_Save: manual, quick, automatic save),
//    a full collection if more than 64 MB were created since the last one: the save's big strings
//    find room in the heap instead of growing it (Boehm's heap never gives memory back to the system);
//  - at the first frame after the write ends, a full collection, always (no threshold): the save's
//    garbage is freed right away instead of letting the heap grow for minutes;
//  - safety net (adjustable): full collection when more than 600 MB were taken since the last collection
//    (at most one every 30 s, never during a suspension); Boehm itself only triggers one when
//    allocations exceed about a third of the walked memory (~700 MB for a 2 GB heap) and grows the
//    heap before getting there;
// Spaced collections (1.29.5, adjustable): mono.dll's GC_free_space_divisor goes from 3 to 1. Boehm triggers a
// collection when the memory created since the last one exceeds (memory to walk / this divisor): measured without the
// net, a 0.7 to 0.8 s collection every 30 to 60 s (about 120 MB created, 30 to 130 MB freed). With 1: about three
// times more memory created between two collections, so three times fewer freezes, for a slightly bigger heap.
// 1.40.2: spaced collections and "finalizer" collections removed are under their own setting "Garbage collector tweaks",
// OFF by default (the 4 identical mono.dll crashes in the finalizer thread appeared with 1.32.x); off = game's values.
// "Finalizer" collections removed (1.32.0, with the same setting): when the heap must grow, Boehm
// (GC_collect_or_expand) also does a full collection if more than 500 objects to finalize were registered since the
// last one ("GC_fo_entries > last_fo_entries + 500"). Every Lua table and function created registers a weak
// reference (WeakReference, which has a finalizer): the threshold is crossed within seconds. Measured with spaced
// collections: 0.7 s collections that free nothing (1 to 8 s after a real one). The 500 threshold (code constant, at
// 0x1571a2) becomes 1,073,741,824; objects to finalize are finalized at the next normal collection. Code checked byte
// for byte before writing.
// (1.29.4, measured over 15 min of play: ALL the 0.6 to 0.85 s freezes in game were these wanted collections: the net at
//  250 MB did one about every 75 s (2 to 4 MB created per second), and the committed heap still went from
//  2.3 to 3.2 GB. Net raised to 600 MB: one collection every 3 to 4 min. Save measured: it only creates
//  ~10 MB (5 MB of JSON text); the collection before now only happens beyond 600 MB taken, and the one after
//  only if the write itself created at least 64 MB: each one added ~0.8 s of freeze for nothing.)
//  - "last collection before out of memory" (adjustable): mono.dll's GC_max_retries goes from 0 to 3; when
//    Windows refuses to grow the heap, Boehm collects and retries instead of returning NIL (game crash);
//  - margin of the collection suspension while loading a game: 1000 -> 600 MB (trade-off: a
//    load climbs less high, so the committed heap stays smaller for the whole game, against about +1 s of
//    loading (one more wanted collection, ~1.2 s each); 400 MB would have cost +1.5 to 3 s, and fast loading
//    remains the goal of this module). Game launch keeps 1000 MB: its heap, ~650 MB, stays well below.
// 1.41.0, after the out-of-memory crash of 28/12/2026 (Mono heap full, committed heap ~2.4 GB, 15 GB of RAM free) and
//  the logs of 26-28/12 (a load suspends at 0.4-1.1 GB in use, reaches 1.3-2.0 GB before its last wanted collection,
//  and the committed heap keeps that peak for the whole game; live data after a load: 1.2-1.5 GB):
//  - loading margin 600 -> 300 MB: the suspended peak is 300 MB lower (and so is the committed heap of the game),
//    for ~1-2 more wanted collections per load (0.3 to 0.9 s each in those logs);
//  - ceiling 1800 MB in use while suspended: beyond, collections resume normally for the rest of the load; a load
//    that starts above 1500 MB (memory left by the previous game) is not suspended at all;
//  - free memory margin during the game: MemoryMargin.cs (ordinary allocations, no native write), ticked from here.
// 1.42.0, after the "Too many heap sections" abort of 31/12/2026: read-only diagnostic of the collector's fixed table of
//  4096 memory blocks (HeapSections.cs), initialised and ticked from here; nothing written in mono.dll.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class GcPauseModule : MonoBehaviour
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        static extern IntPtr GetModuleHandleA(string name);
        [DllImport("mono.dll")]
        static extern long mono_gc_get_heap_size(); // committed heap size (log only)

        // RVA in mono.dll (Castle Story 1.1, Unity 5.6, 64-bit)
        const long RvaDontGc = 0x266bf4;
        static readonly long[] CheckAt = { 0x15717d, 0x383ee }; // "cmp dword ptr [GC_dont_gc], 0"

        // GC_max_retries (QWORD, uninitialized part of .data, equals 0): only read at 0x15726d
        // "cmp rcx, qword ptr [GC_max_retries]"; GC_fail_count (DWORD) read at 0x157261 and written at 0x157274.
        const long RvaMaxRetries = 0x266bd0, RvaFailCount = 0x266bd8;
        const long Retries = 3;
        const long RetryBlockAt = 0x157255;
        static readonly byte[] RetryBlock = Hex("488bcbe847f8ffff85c075478b0571f9100033d28bc8ffc0483b0d5cf9100089055ef91000731b"
            + "488d0d55bf0c00ff15f7b61000488d0d28efffffe87bfcffffeb46488d0d0abf0c00ff15dcb6100033c0eb3a");
        static byte[] Hex(string h)
        {
            var r = new byte[h.Length / 2];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return r;
        }

        // fixed values (former "Moteur" settings: fast loading, one wanted collection every N MB, collection at calm moments)
        const int launchMarginMb = 1000; // game launch (heap ~650 MB at the menu)
        const int loadMarginMb = 300;    // loading a game (1000 until 1.17.0, 600 until 1.40.2; speed / heap size trade-off)
        const long LoadCeilingMb = 1800; // in use while suspended: beyond, normal collections for the rest of the load (1.41.0)
        const long LoadSkipMb = LoadCeilingMb - loadMarginMb; // a load starting above this is not suspended
        static bool calmOn = true;
        // collection at calm moments (in a game): right after a save, or during a pause
        static bool saveDone;
        const long NetMb = 600;          // safety net
        const long PreSaveMinMb = NetMb; // collection before the save only if at least this much was taken since the last one
        const long PostSaveMinMb = 64;   // collection after the save only if the write created at least this much
        static long saveStartMem = -1; static int saveStartGc;
        const float NetEveryS = 30f;
        static float lastNetAt = -1000f;
        static ConfigEntry<bool> netEntry, retriesEntry;
        static IntPtr maxRetries = IntPtr.Zero;
        static long maxRetriesOrig;
        // GC_free_space_divisor (QWORD, .data, equals 3): read at 0x1562b8 and 0x1562ca (min_bytes_allocd), written at 0x157817
        // (GC_set_free_space_divisor)
        const long RvaDivisor = 0x262950, DivisorWanted = 1;
        static IntPtr divisor; static long divisorOrig;
        // GC_collect_or_expand: "mov rax,[last_fo_entries] ; add rax,0x1f4 ; cmp [GC_fo_entries],rax ; jbe"
        const long FoCheckAt = 0x157199, FoImmAt = 0x1571a2;
        static readonly byte[] FoCheck = Hex("488b0540fa10004805f401000048390" + "52bfb10007614");
        const int FoOrig = 0x1f4, FoWanted = 0x40000000;
        static IntPtr foImm;
        [DllImport("kernel32.dll")] static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint prot, out uint old);
        [DllImport("kernel32.dll")] static extern bool FlushInstructionCache(IntPtr proc, IntPtr addr, UIntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        static ConfigEntry<bool> spacedEntry;
        static bool heapSizeOk = true;
        static float pauseFor;
        static bool pauseDone;
        static long baseMem;
        static int baseGc = -1;
        const long CalmMinMb = 200;
        static IntPtr dontGc = IntPtr.Zero;
        static bool paused, sawNotReady;
        static bool launch;            // launch suspension (not a game)
        static float menuAt = -1f;     // main menu appearance
        static float pausedAt;
        static long startMem, stepMem;
        static int collects;
        static int startGc;
        static GcPauseModule inst;
        Harmony harmony;

        void Awake()
        {
            inst = this;
            CfgRename.Drop(BetterIAPlugin.Cfg, "Moteur", "Chargement rapide", "Nettoyage pendant le chargement", "Nettoyage aux moments calmes");
            dontGc = Locate();
            if (dontGc != IntPtr.Zero) try
            {
                harmony = new Harmony("castlestoryfix.betteria.gcpause");
                var prefix = new HarmonyMethod(typeof(GcPauseModule), "LoadPrefix");
                foreach (string name in new[] { "LoadNewGameFromGameParams", "Load" })
                {
                    var m = AccessTools.Method(typeof(Brix.Engine.GameLoader), name);
                    if (m == null) continue;
                    try { harmony.Patch(m, prefix: prefix); }
                    catch (Exception e) { BetterIAPlugin.Log.LogWarning("Fast loading: " + name + " not tracked (" + e.Message + ")"); }
                }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogError("Fast loading: " + e); }
            try
            {
                netEntry = ModSettings.Perf;
                retriesEntry = ModSettings.Perf;
                spacedEntry = ModSettings.GcTweaks;   // 1.40.2: own setting, off by default (see ModSettings.GcTweaks)
                spacedEntry.SettingChanged -= OnSpacedChanged;
                spacedEntry.SettingChanged += OnSpacedChanged;
                retriesEntry.SettingChanged -= OnRetriesChanged; // mod reload: a single subscriber
                retriesEntry.SettingChanged += OnRetriesChanged;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Memory: settings not read (" + e.Message + ")"); }
            HeapSections.Init();   // 1.42.0: heap table diagnostic, read only (HeapSections.cs)
            try { foImm = LocateFo(); }
            catch (Exception e) { foImm = IntPtr.Zero; BetterIAPlugin.Log.LogWarning("\"Finalizer\" collections: inactive (" + e.Message + ")"); }
            try { divisor = LocateDivisor(); ApplyDivisor(); }
            catch (Exception e) { divisor = IntPtr.Zero; BetterIAPlugin.Log.LogWarning("Spaced garbage collections: inactive (" + e.Message + ")"); }
            try { maxRetries = LocateRetries(); ApplyRetries(); }
            catch (Exception e) { maxRetries = IntPtr.Zero; BetterIAPlugin.Log.LogWarning("Last collection before out of memory: inactive (" + e.Message + ")"); }
            // save: collection before the write and end signal, on Asset_Map.Disk_Save (called by
            // Disk_WriteAsNew and Disk_Overwrite: menu save, quick save, auto save)
            bool savePatched = false;
            try
            {
                if (harmony == null) harmony = new Harmony("castlestoryfix.betteria.gcpause");
                MethodBase m = AccessTools.Method(typeof(Brix.Assets.Asset_Map), "Disk_Save", Type.EmptyTypes);
                if (m == null) throw new Exception("Asset_Map.Disk_Save not found");
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(GcPauseModule), "DiskSavePrefix"),
                    postfix: new HarmonyMethod(typeof(GcPauseModule), "DiskSavePostfix"));
                savePatched = true;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Collection before saving: inactive (" + e.Message + ")"); }
            if (!savePatched) try
            {
                // fallback: end signal on the public methods (no collection before the write)
                var post = new HarmonyMethod(typeof(GcPauseModule), "SavePostfix");
                var done = new HashSet<MethodBase>();
                foreach (string name in new[] { "Disk_WriteAsNew", "Disk_Overwrite", "Disk_OverwriteOrWriteAsNew" })
                {
                    MethodBase m = name == "Disk_Overwrite"
                        ? AccessTools.Method(typeof(Brix.Assets.Asset_Map), name, Type.EmptyTypes)
                        : AccessTools.Method(typeof(Brix.Assets.Asset_Map), name, new[] { typeof(Brix.Assets.AssetAuthorType) });
                    if (m == null || !done.Add(m)) continue;
                    try { harmony.Patch(m, postfix: post); }
                    catch (Exception e) { BetterIAPlugin.Log.LogWarning("Collection after saving: " + name + " not tracked (" + e.Message + ")"); }
                }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Collection after saving: inactive (" + e.Message + ")"); }
            try
            {
                UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnAnyScene;
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnAnyScene;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Memory margin: scene changes not tracked (" + e.Message + ")"); }
            // game launch (not a mod reload along the way): suspension until the main menu
            try
            {
                if (dontGc != IntPtr.Zero && Time.realtimeSinceStartup < 30f)
                {
                    UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnScene;
                    UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnScene;
                    menuAt = -1f;
                    Pause();
                    launch = paused;
                }
            }
            catch (Exception e) { launch = false; BetterIAPlugin.Log.LogWarning("Fast loading: launch not tracked (" + e.Message + ")"); }
        }

        static void SavePostfix(object __instance)
        {
            if (__instance is Brix.Assets.Asset_Map) saveDone = true;
        }

        // Right before the write: the save's peak starts from a clean heap (only if useful).
        static void DiskSavePrefix()
        {
            try
            {
                MemoryMargin.SaveSeen();
                if (!calmOn || paused) return;
                int gcs = GC.CollectionCount(0);
                long mem = GC.GetTotalMemory(false);
                saveStartMem = mem; saveStartGc = gcs;
                if (gcs != baseGc) return; // a collection just happened (mark not taken yet): heap already clean
                if (baseGc >= 0 && ((mem - baseMem) >> 20) < PreSaveMinMb) return;
                FullCollect("before the save");
                saveStartMem = GC.GetTotalMemory(false); saveStartGc = GC.CollectionCount(0);
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Collection before saving: " + e.Message); }
        }

        static void DiskSavePostfix()
        {
            saveDone = true; // collection at the first frame after the write ends
            try { MemoryMargin.SaveSeen(); } catch { }
        }

        static string HeapText()
        {
            if (!heapSizeOk) return "";
            try { string h = HeapSections.Text(); return ", committed heap " + (mono_gc_get_heap_size() >> 20) + " MB" + (h.Length > 0 ? ", " + h : ""); }
            catch { heapSizeOk = false; return ""; }
        }

        // Unconditional full collection; the mark (memory right after a collection) is taken exactly.
        static void FullCollect(string why)
        {
            long before = GC.GetTotalMemory(false);
            PerfHarmonyModule.Flush("before a full collection"); // Harmony's Cecil bodies freed by this very collection (PerfHarmony.cs)
            float t = Time.realtimeSinceStartup;
            GC.Collect();
            MemoryMargin.Wanted++;
            long after = GC.GetTotalMemory(false);
            baseMem = after; baseGc = GC.CollectionCount(0);
            BetterIAPlugin.Log.LogInfo("Garbage collection (" + why + "): " + (before >> 20) + " -> " + (after >> 20) + " MB in "
                + ((Time.realtimeSinceStartup - t) * 1000f).ToString("0") + " ms" + HeapText());
        }

        // Full collection at a moment when the game is frozen or stopped anyway (if memory grew enough).
        static void CalmCollect(string why)
        {
            long before = GC.GetTotalMemory(false);
            if (baseGc >= 0 && ((before - baseMem) >> 20) < CalmMinMb) return;
            FullCollect(why);
        }

        void CalmUpdate()
        {
            if (!calmOn) return;
            if (paused) { saveDone = false; return; } // resuming after loading collects anyway
            // after a save (manual or automatic): always, the write is over
            if (saveDone)
            {
                saveDone = false;
                // only if the write really created garbage (a collection during the write: already done)
                long made = saveStartMem >= 0 && GC.CollectionCount(0) == saveStartGc ? (GC.GetTotalMemory(false) - saveStartMem) >> 20 : 0;
                saveStartMem = -1;
                if (made >= PostSaveMinMb) FullCollect("after the save, " + made + " MB created by the write");
            }
            bool ready = false;
            try { ready = Brix.Audio.SoundEngine.GameIsReady; } catch { }
            if (!ready) { pauseFor = 0f; MemoryMargin.NotReady(); return; }
            // mark: memory after the last collection (the game's or ours)
            int gcs = GC.CollectionCount(0);
            bool collected = gcs != baseGc;
            if (collected) { baseGc = gcs; baseMem = GC.GetTotalMemory(false); }
            try { MemoryMargin.Tick(collected, baseMem); } catch (Exception e) { BetterIAPlugin.Log.LogWarning("Memory margin: " + e.Message); }
            // safety net: too much memory taken without a collection
            if (netEntry != null && netEntry.Value)
            {
                float now = Time.realtimeSinceStartup;
                if (now - lastNetAt >= NetEveryS && ((GC.GetTotalMemory(false) - baseMem - MemoryMargin.Garbage) >> 20) >= NetMb)
                {
                    lastNetAt = now;
                    FullCollect("safety net, more than " + NetMb + " MB taken since the last collection");
                }
            }
            if (Time.timeScale <= 0.001f)
            {
                pauseFor += Time.unscaledDeltaTime;
                if (pauseFor > 0.4f && !pauseDone) { pauseDone = true; CalmCollect("game paused"); }
            }
            else { pauseFor = 0f; pauseDone = false; }
        }

        // GC_max_retries: address kept only if the mono.dll code is exactly the known one.
        static IntPtr LocateRetries()
        {
            if (IntPtr.Size != 8) { BetterIAPlugin.Log.LogInfo("Last collection before out of memory: 32-bit game, inactive"); return IntPtr.Zero; }
            IntPtr mod = GetModuleHandleA("mono.dll");
            if (mod == IntPtr.Zero) { BetterIAPlugin.Log.LogWarning("Last collection before out of memory: mono.dll not found, inactive"); return IntPtr.Zero; }
            long b = mod.ToInt64();
            bool ok = Rip(b, 0x157261, new byte[] { 0x8B, 0x05 }, 6, RvaFailCount)               // mov eax, [GC_fail_count]
                && Rip(b, 0x15726d, new byte[] { 0x48, 0x3B, 0x0D }, 7, RvaMaxRetries)            // cmp rcx, [GC_max_retries]
                && Rip(b, 0x157274, new byte[] { 0x89, 0x05 }, 6, RvaFailCount);                  // mov [GC_fail_count], eax
            // the whole block "expansion failure -> GC_fail_count++ < GC_max_retries ? WARN + GC_gcollect_inner : NIL"
            // (0x157255-0x1572a7) must be identical byte for byte (relative displacements included)
            if (ok) for (int i = 0; i < RetryBlock.Length; i++)
                if (Marshal.ReadByte(new IntPtr(b + RetryBlockAt + i)) != RetryBlock[i]) { ok = false; break; }
            if (!ok) { BetterIAPlugin.Log.LogWarning("Last collection before out of memory: unknown mono.dll version, inactive"); return IntPtr.Zero; }
            IntPtr v = new IntPtr(b + RvaMaxRetries);
            long cur = Marshal.ReadInt64(v);
            if (cur < 0 || cur > 16) { BetterIAPlugin.Log.LogWarning("Last collection before out of memory: unexpected value (" + cur + "), inactive"); return IntPtr.Zero; }
            maxRetriesOrig = cur;
            return v;
        }

        // instruction "opcode [rip+disp32]" of length len at RVA at, which must target RVA target
        static bool Rip(long b, long at, byte[] op, int len, long target)
        {
            IntPtr p = new IntPtr(b + at);
            for (int i = 0; i < op.Length; i++) if (Marshal.ReadByte(p, i) != op[i]) return false;
            return at + len + Marshal.ReadInt32(p, op.Length) == target;
        }

        static void OnRetriesChanged(object o, EventArgs e) { ApplyRetries(); }
        static void OnSpacedChanged(object o, EventArgs e) { ApplyDivisor(); }

        static IntPtr LocateDivisor()
        {
            if (IntPtr.Size != 8) return IntPtr.Zero;
            IntPtr mod = GetModuleHandleA("mono.dll");
            if (mod == IntPtr.Zero) { BetterIAPlugin.Log.LogWarning("Spaced garbage collections: mono.dll not found, inactive"); return IntPtr.Zero; }
            long b = mod.ToInt64();
            bool ok = Rip(b, 0x1562b8, new byte[] { 0x48, 0x8B, 0x0D }, 7, RvaDivisor)      // mov rcx, [GC_free_space_divisor]
                && Rip(b, 0x1562ca, new byte[] { 0x48, 0xF7, 0x35 }, 7, RvaDivisor)          // div qword ptr [GC_free_space_divisor]
                && Rip(b, 0x157817, new byte[] { 0x48, 0x89, 0x0D }, 7, RvaDivisor);         // mov [GC_free_space_divisor], rcx
            if (!ok) { BetterIAPlugin.Log.LogWarning("Spaced garbage collections: unknown mono.dll version, inactive"); return IntPtr.Zero; }
            IntPtr v = new IntPtr(b + RvaDivisor);
            long cur = Marshal.ReadInt64(v);
            if (cur < 1 || cur > 16) { BetterIAPlugin.Log.LogWarning("Spaced garbage collections: unexpected value (" + cur + "), inactive"); return IntPtr.Zero; }
            divisorOrig = cur == DivisorWanted ? 3 : cur; // mod reload: the game's original value is 3
            return v;
        }

        static IntPtr LocateFo()
        {
            if (IntPtr.Size != 8) return IntPtr.Zero;
            IntPtr mod = GetModuleHandleA("mono.dll");
            if (mod == IntPtr.Zero) return IntPtr.Zero;
            long b = mod.ToInt64();
            for (int i = 0; i < FoCheck.Length; i++)
            {
                if (b + FoCheckAt + i == b + FoImmAt) { i += 3; continue; } // threshold value: 500 or already changed (reload)
                if (Marshal.ReadByte(new IntPtr(b + FoCheckAt + i)) != FoCheck[i])
                { BetterIAPlugin.Log.LogWarning("\"Finalizer\" collections: unknown mono.dll version, inactive"); return IntPtr.Zero; }
            }
            IntPtr p = new IntPtr(b + FoImmAt);
            int cur = Marshal.ReadInt32(p);
            if (cur != FoOrig && cur != FoWanted) { BetterIAPlugin.Log.LogWarning("\"Finalizer\" collections: unexpected value (" + cur + "), inactive"); return IntPtr.Zero; }
            return p;
        }

        static void WriteFo(int value)
        {
            if (foImm == IntPtr.Zero || Marshal.ReadInt32(foImm) == value) return;
            uint old;
            if (!VirtualProtect(foImm, new UIntPtr(4), 0x40, out old)) { BetterIAPlugin.Log.LogWarning("\"Finalizer\" collections: write refused"); return; }
            Marshal.WriteInt32(foImm, value);
            uint tmp; VirtualProtect(foImm, new UIntPtr(4), old, out tmp);
            FlushInstructionCache(GetCurrentProcess(), foImm, new UIntPtr(4));
        }

        static void ApplyDivisor()
        {
            try
            {
                bool onFo = spacedEntry != null && spacedEntry.Value;
                WriteFo(onFo ? FoWanted : FoOrig);
                if (foImm != IntPtr.Zero) BetterIAPlugin.Log.LogInfo("\"Finalizer\" collections: " + (onFo ? "removed" : "restored") + " (threshold " + Marshal.ReadInt32(foImm) + ")");
                if (divisor == IntPtr.Zero) return;
                bool on = spacedEntry != null && spacedEntry.Value;
                long want = on ? DivisorWanted : divisorOrig;
                if (Marshal.ReadInt64(divisor) != want) Marshal.WriteInt64(divisor, want);
                long now = Marshal.ReadInt64(divisor);
                BetterIAPlugin.Log.LogInfo("Spaced garbage collections: " + (on ? "on" : "off") + " (GC_free_space_divisor " + divisorOrig + " -> " + now + ")");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Spaced garbage collections: " + e.Message); }
        }

        static void ApplyRetries()
        {
            try
            {
                if (maxRetries == IntPtr.Zero) return;
                bool on = retriesEntry == null || retriesEntry.Value;
                long want = on ? Math.Max(Retries, maxRetriesOrig) : maxRetriesOrig;
                long cur = Marshal.ReadInt64(maxRetries);
                if (cur != want) Marshal.WriteInt64(maxRetries, want);
                long now = Marshal.ReadInt64(maxRetries);
                if (now != want) { BetterIAPlugin.Log.LogWarning("Last collection before out of memory: write not taken (" + now + ")"); return; }
                BetterIAPlugin.Log.LogInfo(on
                    ? "Last collection before out of memory: on (GC_max_retries " + maxRetriesOrig + " -> " + now + ": if Windows refuses to grow memory, full collection and retry instead of the crash)"
                    : "Last collection before out of memory: off (GC_max_retries = " + now + ", original value)");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Last collection before out of memory: " + e.Message); }
        }

        static IntPtr Locate()
        {
            try
            {
                if (IntPtr.Size != 8) { BetterIAPlugin.Log.LogInfo("Fast loading: 32-bit game, inactive"); return IntPtr.Zero; }
                IntPtr mod = GetModuleHandleA("mono.dll");
                if (mod == IntPtr.Zero) { BetterIAPlugin.Log.LogWarning("Fast loading: mono.dll not found, inactive"); return IntPtr.Zero; }
                long b = mod.ToInt64();
                foreach (long at in CheckAt)
                {
                    IntPtr p = new IntPtr(b + at);
                    if (Marshal.ReadByte(p) != 0x83 || Marshal.ReadByte(p, 1) != 0x3D || Marshal.ReadByte(p, 6) != 0)
                    { BetterIAPlugin.Log.LogWarning("Fast loading: unknown mono.dll version, inactive"); return IntPtr.Zero; }
                    long target = at + 7 + Marshal.ReadInt32(p, 2);
                    if (target != RvaDontGc)
                    { BetterIAPlugin.Log.LogWarning("Fast loading: unknown mono.dll version, inactive"); return IntPtr.Zero; }
                }
                IntPtr v = new IntPtr(b + RvaDontGc);
                int cur = Marshal.ReadInt32(v);
                if (cur < 0 || cur > 16) { BetterIAPlugin.Log.LogWarning("Fast loading: unexpected value, inactive"); return IntPtr.Zero; }
                BetterIAPlugin.Log.LogInfo("Fast loading: ready");
                return v;
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Fast loading: inactive (" + e.Message + ")");
                return IntPtr.Zero;
            }
        }

        static void OnAnyScene(UnityEngine.SceneManagement.Scene sc, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            try { MemoryMargin.SceneChanged(); } catch { }
            // 1.41.0 (review): a loading abandoned back to the main menu must not leave collections suspended there
            try { if (paused && !launch && sc.name == "SceneMenu") Resume("back to the main menu"); } catch { }
        }

        static void OnScene(UnityEngine.SceneManagement.Scene sc, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (launch && menuAt < 0f && sc.name == "SceneMenu") menuAt = Time.realtimeSinceStartup;
        }

        static void LoadPrefix()
        {
            // a game starts during the launch suspension: it becomes an ordinary loading suspension
            if (paused && launch) { launch = false; sawNotReady = false; pausedAt = Time.realtimeSinceStartup; }
            if (!paused && (GC.GetTotalMemory(false) >> 20) > LoadSkipMb)
            {
                BetterIAPlugin.Log.LogInfo("Fast loading: skipped, " + (GC.GetTotalMemory(false) >> 20) + " MB already in use (more than "
                    + LoadSkipMb + " MB): normal collections for this load");
                return;
            }
            try { Pause(); } catch (Exception e) { BetterIAPlugin.Log.LogError("Fast loading: " + e); }
        }

        static void Pause()
        {
            if (paused || dontGc == IntPtr.Zero) return;
            Marshal.WriteInt32(dontGc, Marshal.ReadInt32(dontGc) + 1);
            paused = true;
            sawNotReady = false;
            pausedAt = Time.realtimeSinceStartup;
            startMem = stepMem = GC.GetTotalMemory(false);
            collects = 0;
            startGc = GC.CollectionCount(0);
            BetterIAPlugin.Log.LogInfo("Fast loading: garbage collections suspended (" + (startMem >> 20) + " MB)");
        }

        // One full collection (cheaper than the game's dozens of small ones), then the pause resumes.
        static void Collect()
        {
            try
            {
                int v = Marshal.ReadInt32(dontGc);
                Marshal.WriteInt32(dontGc, v > 0 ? v - 1 : 0);
                float t = Time.realtimeSinceStartup;
                long before = GC.GetTotalMemory(false);
                GC.Collect();
                Marshal.WriteInt32(dontGc, Marshal.ReadInt32(dontGc) + 1);
                stepMem = GC.GetTotalMemory(false);
                collects++;
                BetterIAPlugin.Log.LogInfo("Fast loading: collection " + (before >> 20) + " -> " + (stepMem >> 20) + " MB in "
                    + ((Time.realtimeSinceStartup - t) * 1000f).ToString("0") + " ms");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogError("Fast loading: " + e); }
        }

        static void Resume(string why)
        {
            if (!paused) return;
            paused = false;
            try
            {
                int v = Marshal.ReadInt32(dontGc);
                Marshal.WriteInt32(dontGc, v > 0 ? v - 1 : 0);
                if (why == "game ready") PerfSaveModule.PrepareAll("end of loading"); // in the same frozen frame, before this collection
                if (why == "game ready" || why == "main menu") { PerfHarmonyModule.Flush("before the collection, " + why); GC.Collect(); } // frees right away the memory left by loading
            }
            catch (Exception e) { BetterIAPlugin.Log.LogError("Fast loading: " + e); }
            long mem = GC.GetTotalMemory(false);
            BetterIAPlugin.Log.LogInfo("Fast loading: collections resumed (" + why + ") after "
                + (Time.realtimeSinceStartup - pausedAt).ToString("0.0") + " s, memory " + (startMem >> 20) + " -> " + (mem >> 20)
                + " MB, " + (GC.CollectionCount(0) - startGc) + " collection(s) of which " + collects + " wanted");
        }

        void Update()
        {
            try { HeapSections.Tick(); } catch { }
            try { CalmUpdate(); } catch (Exception e) { BetterIAPlugin.Log.LogWarning("Collection at calm moments: " + e.Message); calmOn = false; }
            if (!paused) return;
            if (launch)
            {
                float now = Time.realtimeSinceStartup;
                if (menuAt >= 0f && now - menuAt > 3f) { launch = false; Resume("main menu"); return; }
                if (now - pausedAt > 60f) { launch = false; Resume("timeout"); return; }
                if (((GC.GetTotalMemory(false) - stepMem) >> 20) > launchMarginMb) Collect();
                return;
            }
            bool ready = false;
            try { ready = Brix.Audio.SoundEngine.GameIsReady; } catch { }
            if (!ready) sawNotReady = true;
            else if (sawNotReady) { Resume("game ready"); return; }
            if (Time.realtimeSinceStartup - pausedAt > 600f) { Resume("timeout"); return; }
            long inUse = GC.GetTotalMemory(false);
            if ((inUse >> 20) > LoadCeilingMb) { Resume("ceiling of " + LoadCeilingMb + " MB in use reached, normal collections for the rest of the load"); return; }
            if (((inUse - stepMem) >> 20) > loadMarginMb) Collect();
        }

        void OnDestroy()
        {
            launch = false;
            try { UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnScene; } catch { }
            try { UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnAnyScene; } catch { }
            Resume("mod stopped");
            try { if (maxRetries != IntPtr.Zero) Marshal.WriteInt64(maxRetries, maxRetriesOrig); } catch { } // original value
            try { if (divisor != IntPtr.Zero) Marshal.WriteInt64(divisor, divisorOrig); } catch { }
            try { WriteFo(FoOrig); } catch { }
            maxRetries = IntPtr.Zero;
            if (harmony != null) harmony.UnpatchSelf();
            if (inst == this) inst = null;
        }
    }
}
