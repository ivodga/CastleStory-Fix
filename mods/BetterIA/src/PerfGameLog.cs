// Castle Story Fix - Better IA : bursts of warnings of the game log cut (Performance)
//
// The game writes its log (brix.log, folder Temp\Castle Story\logs) with log4net. When the terrain recomputes the
// vegetation of a map chunk (MegaVoxel.UpdateNatureLists), it writes a warning for each tree placed on a block that is
// no longer surface soil ("Invalid tree position: wrong ground type. Proceeding anyway", the game keeps the tree):
// found in the player's logs, ≈ 3,750 lines, in bursts during the game (a line formatted and written to disk each
// time). These lines have no value: the game goes on the same.
// Here: the "Brix.Engine.MegaVoxel" logger is set to ERROR (its warnings are no longer written; it has no error
// message). It only holds these tree warnings and "MegaVoxel con", a debug message.
// Left as they are (checked):
//  - Brix.Game.AI.DestinationResolver (≈ 700 lines, "RepathMoveNext … New path doesn't contain nodes / doesn't
//    connect"): reports real failures of a unit's path recomputation, useful to understand a blockage;
//  - Brix.Game.AI.Thought ("Could not retrieve thoughId", ≈ 200 lines): few, reports a real defect;
//  - Brix.Lua.LuaDriver ("destroyed but not released through Object Pool"): written at scene changes, not during the
//    game, and reports objects destroyed outside the pool (useful for mods).
// The setting is applied again at each scene load (the game may reconfigure its log). Setting off: the original level
// is restored.
// Local: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using log4net;
using log4net.Core;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = log4net.Repository.Hierarchy.Logger;

namespace CastleStoryFix
{
    public class PerfGameLogModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static readonly string[] noisy = { typeof(Brix.Engine.MegaVoxel).FullName };
        static readonly Dictionary<string, Level> original = new Dictionary<string, Level>();
        static bool hooked;
        float next;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => { if (active.Value) Apply(); else Restore(); };
            SceneManager.sceneLoaded += OnScene;
            Apply();
        }

        static void OnScene(Scene s, LoadSceneMode m) { if (active != null && active.Value) Apply(); }

        // also applied again from time to time (a reset of the log by the game resets the levels)
        void Update()
        {
            if (!hooked || !active.Value) return;
            float now = Time.unscaledTime;
            if (now < next) return;
            next = now + 30f;
            Apply();
        }

        static void Apply()
        {
            foreach (string name in noisy)
            {
                try
                {
                    Logger l = LogManager.GetLogger(name).Logger as Logger;
                    if (l == null) throw new Exception("logger \"" + name + "\" of an unexpected type");
                    if (ReferenceEquals(l.Level, Level.Error)) { hooked = true; continue; }
                    if (!original.ContainsKey(name)) original[name] = l.Level;
                    l.Level = Level.Error;
                    hooked = true;
                }
                catch (Exception e)
                {
                    if (!original.ContainsKey("!" + name))
                    {
                        original["!" + name] = null;
                        BetterIAPlugin.Log.LogWarning("Bursts of log warnings cut: " + name + " not set, game behaviour (" + e.Message + ")");
                    }
                }
            }
        }

        static void Restore()
        {
            foreach (var kv in original)
            {
                if (kv.Key.StartsWith("!")) continue;
                try
                {
                    Logger l = LogManager.GetLogger(kv.Key).Logger as Logger;
                    if (l != null && ReferenceEquals(l.Level, Level.Error)) l.Level = kv.Value;
                }
                catch { }
            }
            original.Clear();
        }

        void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnScene;
            try { Restore(); } catch { }
        }
    }
}
