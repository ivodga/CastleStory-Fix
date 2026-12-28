// Castle Story Fix - Better IA: Lua scripts compiled only once
//
// The game reloads the same Lua files dozens of times (each player's menus, panels, tooltips):
// about 1,250 compilations when loading a game for ~150 files. Each compilation costs time
// (more than a second in total) and the Lua engine keeps forever the text and compiled code of each one:
// measured, 1.9 million Lua instructions in memory (200 MB, plus the texts), which every garbage
// collection has to walk again.
// Here: when the same text is reloaded under the same name in the same Lua engine, it is not recompiled; only a
// new function is made on the already compiled code, as the game does after a compilation (Script.MakeClosure,
// same address, same environment table). The result is the same: a file's compiled code never changes
// once produced, and a modified text is recompiled since it no longer matches.
// Covered by the "Optimizations" setting.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class LuaCacheModule : MonoBehaviour
    {
        struct Key { public string Code, Name; }
        sealed class KeyCmp : IEqualityComparer<Key>
        {
            public bool Equals(Key a, Key b) { return string.Equals(a.Name, b.Name) && string.Equals(a.Code, b.Code); }
            public int GetHashCode(Key k) { return (k.Code != null ? k.Code.GetHashCode() : 0) ^ (k.Name != null ? k.Name.GetHashCode() * 31 : 0); }
        }
        sealed class PerScript { public WeakReference Script; public Dictionary<Key, int> Chunks = new Dictionary<Key, int>(new KeyCmp()); }

        delegate DynValue MakeClosureFn(Script script, int address, Table envTable);

        static ConfigEntry<bool> active;
        static readonly List<PerScript> scripts = new List<PerScript>();
        static MakeClosureFn makeClosure;
        static int depth, chunkAddress = -1;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.luacache");
            try
            {
                MethodInfo load = AccessTools.Method(typeof(Script), "LoadString", new[] { typeof(string), typeof(Table), typeof(string) });
                MethodInfo make = AccessTools.Method(typeof(Script), "MakeClosure", new[] { typeof(int), typeof(Table) });
                Type loader = AccessTools.TypeByName("MoonSharp.Interpreter.Tree.Fast_Interface.Loader_Fast");
                MethodInfo chunk = loader != null ? AccessTools.Method(loader, "LoadChunk") : null;
                if (load == null || make == null || chunk == null) throw new Exception("Lua engine method not found");
                if (chunk.ReturnType != typeof(int) || make.ReturnType != typeof(DynValue)) throw new Exception("Lua engine differs from the expected one");
                makeClosure = (MakeClosureFn)Delegate.CreateDelegate(typeof(MakeClosureFn), make);
                harmony.Patch(chunk, postfix: new HarmonyMethod(typeof(LuaCacheModule), "ChunkPostfix"));
                harmony.Patch(load, prefix: new HarmonyMethod(typeof(LuaCacheModule), "LoadPrefix"),
                    postfix: new HarmonyMethod(typeof(LuaCacheModule), "LoadPostfix"), finalizer: new HarmonyMethod(typeof(LuaCacheModule), "LoadFinalizer"));
                BetterIAPlugin.Log.LogInfo("Lua scripts compiled only once: ready");
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                makeClosure = null;
                BetterIAPlugin.Log.LogWarning("Lua scripts compiled only once: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            scripts.Clear(); depth = 0; chunkAddress = -1;
        }

        static Dictionary<Key, int> For(Script s, bool create)
        {
            for (int i = scripts.Count - 1; i >= 0; i--)
            {
                object t = scripts[i].Script.Target;
                if (t == null) { scripts.RemoveAt(i); continue; } // Lua engine gone: its compiled code too
                if (ReferenceEquals(t, s)) return scripts[i].Chunks;
            }
            if (!create) return null;
            var p = new PerScript { Script = new WeakReference(s) };
            scripts.Add(p);
            return p.Chunks;
        }

        // __state: the key to remember after a real compilation (null Code = nothing to remember).
        static bool LoadPrefix(Script __instance, string code, Table globalTable, string codeFriendlyName, ref DynValue __result, out Key __state)
        {
            __state = default(Key);
            depth++;
            if (depth != 1) return true; // nested load: left to the game
            chunkAddress = -1;
            try
            {
                if (makeClosure == null || active == null || !active.Value || code == null || code.StartsWith("MoonSharp_dump_b64::", StringComparison.Ordinal)) return true;
                var key = new Key { Code = code, Name = codeFriendlyName };
                Dictionary<Key, int> chunks = For(__instance, false);
                int address;
                if (chunks != null && chunks.TryGetValue(key, out address))
                {
                    __result = makeClosure(__instance, address, globalTable ?? __instance.Globals);
                    return false;
                }
                __state = key;
            }
            catch (Exception e)
            {
                __state = default(Key);
                Warn(e);
            }
            return true;
        }

        // Address of the code the game just compiled (the one it then passes to MakeClosure).
        static void ChunkPostfix(int __result)
        {
            if (depth == 1) chunkAddress = __result;
        }

        static void LoadPostfix(Script __instance, Key __state, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || depth != 1 || __state.Code == null || chunkAddress < 0) return;
                For(__instance, true)[__state] = chunkAddress;
            }
            catch (Exception e) { Warn(e); }
        }

        static Exception LoadFinalizer(Exception __exception)
        {
            if (depth > 0) depth--;
            if (depth == 0) chunkAddress = -1;
            return __exception;
        }

        static bool warned;
        static void Warn(Exception e)
        {
            if (warned) return;
            warned = true;
            BetterIAPlugin.Log.LogWarning("Lua scripts compiled only once: error, compilation left to the game (" + e.Message + ")");
        }
    }
}
