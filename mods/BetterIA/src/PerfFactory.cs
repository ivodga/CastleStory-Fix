// Castle Story Fix - Better IA: folder of created objects checked without recomputing the path (Performance)
//
// Idea taken from KiwiSavage's Performance mod (CastleStoryRework, mods/Perf/Usine.cs, MIT license,
// https://github.com/KiwiSavage/CastleStoryRework); here only the path check is changed, the filing
// stays the game's.
//
// Each object created by a factory (Factory.OnGameObjectInstantiated -> ReparentToDefault, Factory.cs:386-408) is
// filed in the factory's default folder ("/Jeu/UnclassedObjects", or "/Jeu/Environnement/BlockEngine"
// for placed blocks). Before filing, the game checks this folder is still in the right place by recomputing its
// full path (GameObjectExtender.FullPath: borrowed list, StringBuilder, name of each parent read as a string,
// final string), then compares it to the wanted path: a few hundred bytes of garbage per created object
// (measured by KiwiSavage: 25,000 elements created when opening a menu), all to be cleaned by the garbage collector.
// Here: once the folder is checked as the game does (same FullPath, same comparison), the folder, the wanted
// path and its parent chain (Transform references) are remembered. As long as the folder exists, the wanted path
// is the same string and each parent in the chain is the same object, the full path is necessarily the same: the
// object is filed directly (same SetParent(folder) call as the game, world position kept). Only case not followed:
// a folder or one of its parents RENAMED without being moved; the game never renames these folders (they are created
// by GameObjectResolver.FindOrCreateGameObject and Neo.ClasseMoi, destroyed by Neo.EffaceMoi: Neo.cs:250-290).
// Covered by the "Optimizations" setting; off: the game's check on every object.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.External.Factories;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfFactoryModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<Factory, Transform> folderOf;
        Harmony harmony;

        sealed class State
        {
            public Transform Folder;
            public string Path;
            public bool Refused;  // path of this folder differs from the wanted path: the game will look it up for every object
            public readonly List<Transform> Parents = new List<Transform>(4);
        }
        static readonly Dictionary<Factory, State> states = new Dictionary<Factory, State>(SameRef<Factory>.Instance);
        static int fast, checkedCount;
        static bool reportDone;
        static float nextReport;
        static readonly List<Factory> dead = new List<Factory>();

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => states.Clear();
            try
            {
                folderOf = Fields.Getter<Factory, Transform>("_defaultParent");
                var m = AccessTools.Method(typeof(Factory), "ReparentToDefault", new[] { typeof(Transform) });
                if (m == null) throw new Exception("Factory.ReparentToDefault not found");
                harmony = new Harmony("castlestoryfix.betteria.perfusine");
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(PerfFactoryModule), "Prefix"), postfix: new HarmonyMethod(typeof(PerfFactoryModule), "Postfix"));
                BetterIAPlugin.Log.LogInfo("Folder of created objects checked once: ready");
            }
            catch (Exception e)
            {
                try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
                harmony = null;
                BetterIAPlugin.Log.LogWarning("Folder of created objects checked once: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void OnDestroy() { try { if (harmony != null) harmony.UnpatchSelf(); } catch { } states.Clear(); }

        void Update()
        {
            // once at the first object filed here, then only if the game had to check a folder again since
            if (fast == 0 || (reportDone && checkedCount == 0) || Time.unscaledTime < nextReport) return;
            nextReport = Time.unscaledTime + 300f;
            reportDone = true;
            BetterIAPlugin.Log.LogInfo("Folder of created objects: " + fast + " object(s) filed without recomputing the path, " + checkedCount + " check(s) like the game");
            fast = 0; checkedCount = 0;
        }

        // true: the game does as usual (full check), and Postfix remembers the checked folder.
        // __state: 0 to check by Postfix, 1 filed here, 2 folder already known as refused (nothing to remember)
        static bool Prefix(Factory __instance, Transform newObject, out int __state)
        {
            __state = 0;
            try
            {
                if (active == null || !active.Value || __instance == null || newObject == null) return true;
                Transform d = folderOf(__instance);
                if (d == null) return true;                           // destroyed or never found: the game looks for it
                State e;
                if (!states.TryGetValue(__instance, out e) || !ReferenceEquals(e.Folder, d) || !ReferenceEquals(e.Path, __instance.InstantiatedObjectDefaultPath)) return true;
                if (e.Refused) { __state = 2; return true; }  // the game looks it up, as usual, with no new computation here
                // parent chain unchanged (same objects, same depth)
                Transform t = d.parent;
                for (int i = 0; i < e.Parents.Count; i++)
                {
                    if (!ReferenceEquals(t, e.Parents[i]) || t == null) return true;
                    t = t.parent;
                }
                if (!ReferenceEquals(t, null)) return true;           // deeper than before
                newObject.SetParent(d);                               // same call as the game (Factory.cs:408)
                fast++;
                __state = 1;
                return false;
            }
            catch { return true; }
        }

        // After the game's check: folder remembered only if its path really is the wanted path (otherwise the game
        // will look it up again at the next object, and so will we).
        static void Postfix(Factory __instance, int __state)
        {
            if (__state != 0) return;   // filed here, or folder already known as refused
            try
            {
                if (active == null || !active.Value || __instance == null) return;
                checkedCount++;
                Transform d = folderOf(__instance);
                string path = __instance.InstantiatedObjectDefaultPath;
                if (d == null || path == null) { states.Remove(__instance); return; }
                State e;
                if (!states.TryGetValue(__instance, out e))
                {
                    if (states.Count >= 64) Purge();
                    e = new State();
                    states[__instance] = e;
                }
                e.Folder = d;
                e.Path = path;
                e.Refused = d.gameObject.FullPath() != path;
                e.Parents.Clear();
                if (e.Refused) return;
                for (Transform t = d.parent; t != null; t = t.parent)
                {
                    e.Parents.Add(t);
                    if (e.Parents.Count > 64) { states.Remove(__instance); return; }
                }
            }
            catch { if (__instance != null) states.Remove(__instance); }
        }

        // destroyed factories (scene change) removed
        static void Purge()
        {
            dead.Clear();
            foreach (KeyValuePair<Factory, State> kv in states) if (kv.Key == null) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++) states.Remove(dead[i]);
            dead.Clear();
        }
    }
}
