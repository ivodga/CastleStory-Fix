// Castle Story Fix - Better IA : task beacon text redone only when the crew changes (Performance)
//
// Every frame, each task beacon (BaliseOverheadDisplayDriver.BrixUpdate) rebuilds the text of its label
// "x <crew>/<maximum>" (BuildString): a (crew, maximum) pair is created, then two lookups in the dictionary of texts
// already made, while the text only depends on these two numbers.
// Here: the last texts returned by the game are kept with their two numbers (8 at most); as long as the task's crew
// and maximum are the same, the same text (the same string as the game, taken from its dictionary) is returned without
// redoing anything. Otherwise, or without a task, game computation.
// Local display: nothing changes in the game or on the network.
using System;
using BepInEx.Configuration;
using Brix.Game.AI;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfBeaconsModule : MonoBehaviour
    {
        const int Size = 8;
        static ConfigEntry<bool> active;
        static readonly int[] crews = new int[Size], maximums = new int[Size];
        static readonly string[] texts = new string[Size];
        static int next;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => Clear();
            harmony = new Harmony("castlestoryfix.betteria.perf.balises");
            try
            {
                harmony.Patch(Fields.Need(typeof(BaliseOverheadDisplayDriver), "BuildString", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfBeaconsModule), "TextPrefix"),
                    postfix: new HarmonyMethod(typeof(PerfBeaconsModule), "TextPostfix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter task beacon text: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void Clear()
        {
            for (int i = 0; i < Size; i++) texts[i] = null;
        }

        // __state: the task read (null: nothing to keep)
        static bool TextPrefix(BaliseOverheadDisplayDriver __instance, ref string __result, out Project __state)
        {
            __state = null;
            if (active == null || !active.Value) return true;
            if (__instance.balise == null) return true;
            Project p = __instance.balise.project;
            if (p == null) return true; // the game returns "x 0"
            int crew = p.CrewCount(), maximum = p.MaximumCrewSize;
            for (int i = 0; i < Size; i++)
            {
                if (texts[i] != null && crews[i] == crew && maximums[i] == maximum)
                {
                    __result = texts[i];
                    return false;
                }
            }
            __state = p;
            return true;
        }

        static void TextPostfix(string __result, Project __state)
        {
            if (__state == null || __result == null) return;
            try
            {
                int i = next;
                next = (next + 1) % Size;
                crews[i] = __state.CrewCount();
                maximums[i] = __state.MaximumCrewSize;
                texts[i] = __result;
            }
            catch { }
        }

        void OnDestroy()
        {
            Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
