// Castle Story Fix - Better IA: first save prepared in advance (Performance)
//
// Measured (save probe, Debug Tools) in the same game: first save 3.25 s, second 0.83 s.
// The difference is in the JSON object state (GetJsonGameState): on the first write, Json.NET builds,
// for each kind of component met, its serialization description (contract: list of fields, converters,
// accessors), hence 30 to 400 ms for some objects alone. These contracts are kept afterwards (game settings cached
// per target, Io.GetSaveSerializerSettings), hence a fast second save.
// Here: at the end of loading, in the frame where the game is frozen anyway (right before the "game ready" garbage
// collection of fast loading, GcPause.cs), the contracts of every kind of component of the objects to save
// (GameObjectSerializer queue) are requested from the same resolver as the save, with the types of their fields
// (3 levels); the garbage of this work goes with that collection. Nothing is written or serialized:
// only the preparation the first save would have done is done during loading. Kinds of objects that appear
// later are picked up every 2 min, in slices of 1.5 ms per frame at most.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfSaveModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static readonly HashSet<Type> done = new HashSet<Type>();
        static readonly Queue<KeyValuePair<Type, int>> todo = new Queue<KeyValuePair<Type, int>>();
        static FieldInfo fiQueue; static PropertyInfo piInstance; static MethodInfo miSettings;
        static readonly List<Component> comps = new List<Component>();
        float readySince = -1f, nextGather; double spentMs; int resolved; bool reported;
        const float BudgetMs = 1.5f;

        void Awake()
        {
            active = ModSettings.Perf;
            try
            {
                Type ser = AccessTools.TypeByName("Brix.IO.Serialization.GameObjectSerializer");
                Type io = AccessTools.TypeByName("Brix.IO.Serialization.Io");
                fiQueue = ser != null ? AccessTools.Field(ser, "_saveQueue") : null;
                piInstance = ser != null ? AccessTools.Property(ser, "Instance") : null;
                miSettings = io != null ? AccessTools.Method(io, "GetSaveSerializerSettings", new[] { typeof(string) }) : null;
                if (fiQueue == null || piInstance == null || miSettings == null) throw new Exception("game serializer not found");
            }
            catch (Exception e) { fiQueue = null; BetterIAPlugin.Log.LogWarning("First save prepared: inactive (" + e.Message + ")"); }
        }

        void Update()
        {
            if (fiQueue == null || !active.Value) return;
            try
            {
                bool ready = false;
                try { ready = Brix.Audio.SoundEngine.GameIsReady; } catch { }
                if (!ready) { readySince = -1f; return; }
                float now = Time.realtimeSinceStartup;
                if (readySince < 0f)
                {
                    readySince = now; nextGather = now + 120f;
                    if (!preparedAtLoad) PrepareAll("first frame of the game"); // fast loading missing: done here
                    preparedAtLoad = false;
                    return;
                }
                if (now >= nextGather) { nextGather = now + 120f; Gather(); }
                if (todo.Count > 0) Step();
                else if (!reported && resolved > 0)
                {
                    reported = true;
                    BetterIAPlugin.Log.LogInfo("First save prepared: " + resolved + " serialization contract(s) ready in " + spentMs.ToString("0") + " ms spread out");
                }
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("First save prepared: " + e.Message); fiQueue = null; }
        }

        static bool preparedAtLoad;
        // Called by fast loading (GcPause.Resume "game ready"), right before its garbage collection.
        public static void PrepareAll(string when)
        {
            if (fiQueue == null || active == null || !active.Value) return;
            try
            {
                var sw = Stopwatch.StartNew();
                int before = resolvedAll;
                Gather();
                IContractResolver r = Resolver();
                while (r != null && todo.Count > 0) ResolveOne(r);
                todo.Clear();
                preparedAtLoad = true;
                BetterIAPlugin.Log.LogInfo("First save prepared (" + when + "): " + (resolvedAll - before) + " serialization contract(s) in " + sw.Elapsed.TotalMilliseconds.ToString("0") + " ms");
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("First save prepared: " + e.Message); }
        }
        static int resolvedAll;

        static IContractResolver Resolver()
        {
            var settings = miSettings.Invoke(null, new object[] { "save" }) as JsonSerializerSettings;
            return settings != null ? settings.ContractResolver : null;
        }

        static void Gather()
        {
            object inst = piInstance.GetValue(null, null);
            var queue = inst != null ? fiQueue.GetValue(inst) as System.Collections.IEnumerable : null;
            if (queue == null) return;
            var seen = new HashSet<Type>();
            foreach (object o in queue)
            {
                var c = o as Component;
                if (c == null) continue;
                comps.Clear();
                c.GetComponentsInChildren(true, comps);
                foreach (Component k in comps)
                {
                    if (k == null) continue;
                    Type t = k.GetType();
                    if (done.Contains(t) || !seen.Add(t)) continue;
                    todo.Enqueue(new KeyValuePair<Type, int>(t, 0));
                }
            }
            comps.Clear();
            Type go = typeof(GameObject);
            if (!done.Contains(go) && seen.Add(go)) todo.Enqueue(new KeyValuePair<Type, int>(go, 0));
        }

        void Step()
        {
            IContractResolver r = Resolver();
            if (r == null) { todo.Clear(); return; }
            var sw = Stopwatch.StartNew();
            int b0 = resolvedAll;
            while (todo.Count > 0 && sw.Elapsed.TotalMilliseconds < BudgetMs) ResolveOne(r);
            resolved += resolvedAll - b0;
            spentMs += sw.Elapsed.TotalMilliseconds;
        }

        static void ResolveOne(IContractResolver r)
        {
                var kv = todo.Dequeue();
                Type t = kv.Key;
                if (t == null || !done.Add(t)) return;
                JsonContract c;
                try { c = r.ResolveContract(t); } catch { return; }
                resolvedAll++;
                if (kv.Value >= 3 || c == null) return;
                var oc = c as JsonObjectContract;
                if (oc != null)
                    foreach (JsonProperty p in oc.Properties)
                        if (!p.Ignored && p.PropertyType != null && !done.Contains(p.PropertyType)) todo.Enqueue(new KeyValuePair<Type, int>(p.PropertyType, kv.Value + 1));
                var ac = c as JsonArrayContract;
                if (ac != null && ac.CollectionItemType != null && !done.Contains(ac.CollectionItemType)) todo.Enqueue(new KeyValuePair<Type, int>(ac.CollectionItemType, kv.Value + 1));
                var dc = c as JsonDictionaryContract;
                if (dc != null && dc.DictionaryValueType != null && !done.Contains(dc.DictionaryValueType)) todo.Enqueue(new KeyValuePair<Type, int>(dc.DictionaryValueType, kv.Value + 1));
        }
    }
}
