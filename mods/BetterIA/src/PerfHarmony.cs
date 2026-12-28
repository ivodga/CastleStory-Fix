// Castle Story Fix - Better IA: Harmony memory freed (Performance)
//
// HarmonyX (BepInEx 5.4.23, 0Harmony.dll shared by all mods) keeps, for every method patched by any
// mod, a ManagedMethodPatcher in PatchManager.MethodPatchers (never cleared). Its private field hookBody receives
// the Cecil body of the rewritten method at every patch (ManagedMethodPatcher.Manipulator: hookBody = ctx.Body), and
// this body holds a whole Cecil module (imported types, methods, instructions): ~120 MB and ~1.5 M objects in game,
// which the Boehm garbage collector walks at every collection.
//
// Checked in the real 0Harmony.dll (md5 4705aa1c7a9795d2787722bc8c419ae8): hookBody has only one read, in the
// catch of ManagedMethodPatcher.DetourTo (error message of the current patch), through HarmonyException.Create, which
// accepts null (ILManipulator.GetInstructions(null) returns null -> empty dictionary). Every patch or unpatch
// goes through DetourTo -> ILHook.Apply -> Manipulator, which rewrites hookBody BEFORE that catch: the field is
// rebuilt at every repatch. No other DLL of BepInEx/core or of the mods reads it.
// HarmonyX lock order: PatchProcessor.locker (Patch, Unpatch, PatchClassProcessor) then
// MethodPatchers (GetMethodPatcher); the same ones are taken in the same order, without waiting (TryEnter: if a
// patch is in progress on another thread, retry later). MonoMod.Utils.ReflectionHelper.ResolveReflectionCache
// (text key -> WeakReference) is a pure cache, guarded by its own lock: cleared separately, outside the other two.
//
// When: once a few seconds after plugin loading ends, then every 60 s (only if
// a body needs flushing), and right before the full collections of GcPause.cs. Nothing per frame (one time test).
// Reflection only, cached once; if a field is missing (other HarmonyX version): warning, inactive.
using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfHarmonyModule : MonoBehaviour
    {
        const string Title = "Harmony memory freed";
        const float Every = 60f;      // interval between two flushes (s)
        const float FirstDelay = 5f;  // after the first frame (all plugins are loaded)

        static ConfigEntry<bool> active;
        static bool ready;            // reflection resolved
        static bool broken;           // disabled (field not found or error)
        static bool firstDone;
        static float firstAt = -1f, nextAt;
        static int total;             // bodies flushed since launch

        static object locker;         // PatchProcessor.locker
        static IDictionary patchers;  // PatchManager.MethodPatchers
        static Type tManaged;         // ManagedMethodPatcher
        static FieldInfo fHookBody;   // ManagedMethodPatcher.hookBody
        static IDictionary resolveCache; // MonoMod.Utils.ReflectionHelper.ResolveReflectionCache (optional)
        static PropertyInfo pInstructions; // Mono.Cecil.Cil.MethodBody.Instructions (estimate for the first flush)
        static FieldInfo fLoaded;     // BepInEx.Bootstrap.Chainloader._loaded (optional)

        void Awake()
        {
            try
            {
                active = ModSettings.Perf;
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning(Title + ": setting not read (" + e.Message + ")"); }
            try { Resolve(); }
            catch (Exception e) { Off("reflection impossible (" + e.Message + ")"); }
            firstAt = -1f;
        }

        static void Off(string why)
        {
            broken = true; ready = false;
            try { BetterIAPlugin.Log.LogWarning(Title + ": inactive, " + why); } catch { }
        }

        static void Resolve()
        {
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Assembly h = typeof(Harmony).Assembly;
            Type tPM = h.GetType("HarmonyLib.Public.Patching.PatchManager", false);
            tManaged = h.GetType("HarmonyLib.Public.Patching.ManagedMethodPatcher", false);
            if (tPM == null || tManaged == null) { Off("HarmonyX types not found (other version?)"); return; }
            FieldInfo fMP = tPM.GetField("MethodPatchers", S);
            fHookBody = tManaged.GetField("hookBody", I);
            FieldInfo fLock = typeof(PatchProcessor).GetField("locker", S);
            if (fMP == null || fHookBody == null || fLock == null) { Off("HarmonyX fields not found (other version?)"); return; }
            if (fHookBody.FieldType.IsValueType || fHookBody.FieldType.FullName != "Mono.Cecil.Cil.MethodBody")
            { Off("hookBody of unexpected type (" + fHookBody.FieldType.FullName + ")"); return; }
            patchers = fMP.GetValue(null) as IDictionary;
            locker = fLock.GetValue(null);
            if (patchers == null || locker == null) { Off("MethodPatchers or locker missing"); return; }
            try { pInstructions = fHookBody.FieldType.GetProperty("Instructions", I); } catch { pInstructions = null; }
            // MonoMod cache: optional (without it, only hookBody is flushed)
            try
            {
                Type tRH = null;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == "MonoMod.Utils") { tRH = a.GetType("MonoMod.Utils.ReflectionHelper", false); if (tRH != null) break; }
                FieldInfo fRC = tRH != null ? tRH.GetField("ResolveReflectionCache", S) : null;
                resolveCache = fRC != null ? fRC.GetValue(null) as IDictionary : null;
                if (resolveCache == null) BetterIAPlugin.Log.LogWarning(Title + ": MonoMod cache not found, only Harmony is flushed");
            }
            catch (Exception e) { resolveCache = null; BetterIAPlugin.Log.LogWarning(Title + ": MonoMod cache not read (" + e.Message + ")"); }
            try { fLoaded = typeof(BepInEx.Bootstrap.Chainloader).GetField("_loaded", S); if (fLoaded != null && fLoaded.FieldType != typeof(bool)) fLoaded = null; }
            catch { fLoaded = null; }
            ready = true;
        }

        void Update()
        {
            if (!ready || broken || active == null || !active.Value) return;
            float now = Time.realtimeSinceStartup;
            if (!firstDone)
            {
                if (firstAt < 0f) firstAt = now + FirstDelay;
                if (now < firstAt) return;
                firstAt = now + 2f; // if the flush could not happen (patching in progress on another thread): retry in 2 s
                try { if (fLoaded != null && !(bool)fLoaded.GetValue(null)) return; } catch { fLoaded = null; }
                Flush("end of mod loading");
                return;
            }
            if (now >= nextAt) Flush(null);
        }

        // Also called by GcPause right before a full collection. Never throws to the caller.
        internal static void Flush(string why)
        {
            if (!ready || broken || active == null || !active.Value) return;
            nextAt = Time.realtimeSinceStartup + Every;
            int n = 0, cacheN = 0;
            long instr = 0;
            bool estimate = !firstDone && pInstructions != null;
            bool gotLocks = false;
            try
            {
                // same order as HarmonyX: PatchProcessor.locker then MethodPatchers; without waiting
                if (Monitor.TryEnter(locker))
                {
                    try
                    {
                        if (Monitor.TryEnter(patchers))
                        {
                            try
                            {
                                gotLocks = true;
                                foreach (object mp in patchers.Values)
                                {
                                    if (mp == null || !tManaged.IsInstanceOfType(mp)) continue;
                                    object body = fHookBody.GetValue(mp);
                                    if (body == null) continue;
                                    if (estimate)
                                    {
                                        try { ICollection c = pInstructions.GetValue(body, null) as ICollection; if (c != null) instr += c.Count; }
                                        catch { estimate = false; }
                                    }
                                    fHookBody.SetValue(mp, null);
                                    n++;
                                }
                            }
                            finally { Monitor.Exit(patchers); }
                        }
                    }
                    finally { Monitor.Exit(locker); }
                }
                if (!gotLocks) { nextAt = Time.realtimeSinceStartup + 2f; return; } // patching in progress elsewhere: soon
                // MonoMod cache: its own lock, taken alone (no other lock held here)
                if (resolveCache != null && (n > 0 || !firstDone) && Monitor.TryEnter(resolveCache))
                {
                    try { cacheN = resolveCache.Count; if (cacheN > 0) resolveCache.Clear(); }
                    finally { Monitor.Exit(resolveCache); }
                }
            }
            catch (Exception e) { Off("error during the flush (" + e.Message + ")"); return; }
            total += n;
            try
            {
                if (!firstDone)
                {
                    firstDone = true;
                    // estimate from out-of-game measurements (Cecil body + retained module): ~10 KB per method + ~0.4 KB per instruction
                    string est = estimate && n > 0 ? ", about " + ((n * 10L + instr * 2L / 5L) >> 10) + " MB freed" : "";
                    BetterIAPlugin.Log.LogInfo(Title + " (" + (why ?? "periodic flush") + "): " + n + " patched method(s) flushed"
                        + (estimate && n > 0 ? " (" + instr + " Cecil instructions)" : "") + est
                        + (resolveCache != null ? ", MonoMod cache: " + cacheN + " entry(ies)" : "") + "; then every " + Every + " s");
                }
                else if (n > 0) BetterIAPlugin.Log.LogDebug(Title + " (" + (why ?? "periodic flush") + "): " + n + " method(s) flushed, " + total + " since launch");
            }
            catch { }
        }
    }
}
