// Castle Story Fix - Better IA: two navigation debug strings no longer built (Performance)
//
// On every requested move, the game builds two strings that only serve debugging:
//  1. NavigationNodes._NavigateTo: the label "Navigate to " + location of a tree node. Location does not
//     override ToString, so the text is always "Navigate to <type name>" (e.g. ObjectLocation).
//     The label is read nowhere (NodeRun.Label is never read, neither by the game, nor Lua, nor a mod).
//     Here: the same text, kept once per Location type (if the type has its own ToString, the game's computation).
//  2. SearchPathRequest.InitOrginAndDestination: LastSearchedGameObject = Location.Object.name, a new string
//     per path search, in a field nothing reads (no code of the game, Lua or mods).
//     Here: a fixed text instead of the name (the game's "object present or not" check is kept).
// No unit choice changes. Host and players: purely local.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Game.AI.Nodes;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfNavigationModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static volatile bool on;
        Harmony harmony;
        static int patched;

        public const string NameNotRead = "(name not read)";
        static readonly Dictionary<Type, string> labels = new Dictionary<Type, string>();

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            harmony = new Harmony("castlestoryfix.betteria.perf.navigation");
            try
            {
                patched = 0;
                harmony.Patch(Fields.Need(typeof(NavigationNodes), "_NavigateTo"),
                    transpiler: new HarmonyMethod(typeof(PerfNavigationModule), "LabelTranspiler"));
                harmony.Patch(Fields.Need(typeof(SearchPathRequest), "InitOrginAndDestination"),
                    transpiler: new HarmonyMethod(typeof(PerfNavigationModule), "NameTranspiler"));
                if (patched != 2) throw new Exception(patched + " replacement(s), 2 expected");
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Navigation without debug text: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void Update()
        {
            on = active != null && active.Value;
        }

        void OnDestroy()
        {
            on = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }

        // Replaces: ldstr "Navigate to " ; ldarg.1 ; call string.Concat(object, object)
        // with    : nop ; ldarg.1 ; call Label(object)
        static IEnumerable<CodeInstruction> LabelTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo concat = AccessTools.Method(typeof(string), "Concat", new[] { typeof(object), typeof(object) });
            MethodInfo label = AccessTools.Method(typeof(PerfNavigationModule), "Label");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i + 2 < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Ldstr && (list[i].operand as string) == "Navigate to "
                    && list[i + 1].opcode == OpCodes.Ldarg_1
                    && list[i + 2].opcode == OpCodes.Call && Equals(list[i + 2].operand, concat))
                {
                    var nop = new CodeInstruction(OpCodes.Nop);
                    nop.labels.AddRange(list[i].labels);
                    nop.blocks.AddRange(list[i].blocks);
                    list[i] = nop;
                    var call = new CodeInstruction(OpCodes.Call, label);
                    call.labels.AddRange(list[i + 2].labels);
                    call.blocks.AddRange(list[i + 2].blocks);
                    list[i + 2] = call;
                    n++;
                }
            }
            if (n != 1) throw new Exception(n + " \"Navigate to\" label(s) found, 1 expected");
            patched++;
            return list;
        }

        // Same text as string.Concat("Navigate to ", location).
        public static string Label(object location)
        {
            if (!on || location == null) return string.Concat("Navigate to ", location);
            Type t = location.GetType();
            string s;
            lock (labels)
            {
                if (labels.TryGetValue(t, out s)) return s ?? string.Concat("Navigate to ", location);
                MethodInfo ts = t.GetMethod("ToString", Type.EmptyTypes);
                // object's ToString: the text depends only on the type, it can be kept
                s = (ts != null && ts.DeclaringType == typeof(object)) ? string.Concat("Navigate to ", location) : null;
                labels[t] = s;
            }
            return s ?? string.Concat("Navigate to ", location);
        }

        // Replaces the Object.get_name call before stfld LastSearchedGameObject with NameRead(Object).
        static IEnumerable<CodeInstruction> NameTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getName = AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name");
            FieldInfo field = AccessTools.Field(typeof(SearchPathRequest), "LastSearchedGameObject");
            MethodInfo nameRead = AccessTools.Method(typeof(PerfNavigationModule), "NameRead");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && Equals(list[i].operand, getName))
                {
                    bool followed = false;
                    for (int k = i + 1; k < list.Count && k <= i + 3; k++)
                        if (list[k].opcode == OpCodes.Stfld && Equals(list[k].operand, field)) { followed = true; break; }
                    if (!followed) continue;
                    var call = new CodeInstruction(OpCodes.Call, nameRead);
                    call.labels.AddRange(list[i].labels);
                    call.blocks.AddRange(list[i].blocks);
                    list[i] = call;
                    n++;
                }
            }
            if (n != 1) throw new Exception(n + " name read(s) found, 1 expected");
            patched++;
            return list;
        }

        public static string NameRead(UnityEngine.Object o)
        {
            return on ? NameNotRead : o.name;
        }
    }
}
