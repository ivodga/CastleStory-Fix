// Castle Story Fix - Better IA: unit names no longer read for disabled log lines (Performance)
//
// On every task started or finished, the game prepares an info log line:
//  - Goal.WrapTask: "<name> started task#... with description ...";
//  - Task.OnFinally: "<name> finished task#..." or "<name> failed task#...".
// The game log only writes warnings (WARN level, Info/logging.xml): the line is thrown away, but the unit's
// name (UnityEngine.Object.name) is read first, which builds a new string each time.
// Here: the .name call that prepares these lines is replaced by GoalName / TaskName, which return the real name if
// the Goal / Task log writes info, and a fixed text otherwise (the line is then not written: nothing
// changes). The other uses of the name (Task.Description, Task.GetLog) are not touched.
// Local: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using Brix.Game.AI;
using Brix.Utils.Logging;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfTaskLogModule : MonoBehaviour
    {
        const string NameNotRead = "(name not read)";
        static ConfigEntry<bool> active;
        static bool on;
        static BrixLogger goalLog, taskLog;
        static FieldInfo goalField, taskField;
        static string failure;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            active.SettingChanged += (s, e) => on = active.Value;
            harmony = new Harmony("castlestoryfix.betteria.perf.journaltaches");
            try
            {
                goalField = LoggerField(typeof(Goal));
                Hook(Fields.Need(typeof(Goal), "WrapTask", new[] { typeof(Labor), typeof(GameObject) }));
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Unit names no longer read for the disabled log: Goal.WrapTask not hooked, game behaviour (" + e.GetBaseException().Message + ")");
            }
            try
            {
                taskField = LoggerField(typeof(Task));
                Hook(Fields.Need(typeof(Task), "OnFinally", Type.EmptyTypes));
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Unit names no longer read for the disabled log: Task.OnFinally not hooked, game behaviour (" + e.GetBaseException().Message + ")");
            }
        }

        void Hook(MethodInfo m)
        {
            failure = null;
            try
            {
                harmony.Patch(m, transpiler: new HarmonyMethod(typeof(PerfTaskLogModule), "NameTranspiler"));
                if (failure != null) throw new Exception(failure);
            }
            catch
            {
                // transpiler removed: the function stays the game's
                try { harmony.Unpatch(m, HarmonyPatchType.Transpiler, harmony.Id); } catch { }
                throw;
            }
        }

        // field checked when hooking, read on the first call (the game has then created its log itself)
        static FieldInfo LoggerField(Type t)
        {
            FieldInfo f = AccessTools.Field(t, "logger");
            if (f == null || !f.IsStatic || f.FieldType != typeof(BrixLogger)) throw new Exception(t.Name + ".logger not found");
            return f;
        }

        static bool InfoOff(ref BrixLogger log, FieldInfo field)
        {
            if (log == null)
            {
                log = field != null ? field.GetValue(null) as BrixLogger : null;
                if (log == null) return false; // unknown: real name, like the game
            }
            return !log.IsInfoEnabled;
        }

        // Replaces each "callvirt Object::get_name()" followed (within 12 instructions, with no other name call
        // in between) by a "callvirt BrixLogger::InfoFormat<string,int,string>" with a call to the replacement.
        // Expected count: 1 in Goal.WrapTask, 2 in Task.OnFinally; otherwise nothing is changed (transpiler removed).
        static IEnumerable<CodeInstruction> NameTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int expected = -1;
            MethodInfo replacement = null;
            if (original != null && original.DeclaringType == typeof(Goal) && original.Name == "WrapTask")
            { expected = 1; replacement = AccessTools.Method(typeof(PerfTaskLogModule), "GoalName"); }
            else if (original != null && original.DeclaringType == typeof(Task) && original.Name == "OnFinally")
            { expected = 2; replacement = AccessTools.Method(typeof(PerfTaskLogModule), "TaskName"); }
            MethodInfo getName = AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name");
            var list = new List<CodeInstruction>(instructions);
            var found = new List<int>();
            for (int i = 0; i < list.Count; i++)
            {
                if ((list[i].opcode != OpCodes.Callvirt && list[i].opcode != OpCodes.Call) || !Equals(list[i].operand, getName)) continue;
                for (int k = i + 1; k < list.Count && k <= i + 12; k++)
                {
                    MethodInfo m = list[k].operand as MethodInfo;
                    if (m == null) continue;
                    if (Equals(m, getName)) break;
                    if (m.Name == "InfoFormat" && m.DeclaringType == typeof(BrixLogger)) { found.Add(i); break; }
                }
            }
            if (found.Count != expected || replacement == null)
            {
                failure = found.Count + " name read(s) for the log found, " + expected + " expected";
                return list;
            }
            foreach (int i in found)
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = replacement;
            }
            return list;
        }

        public static string GoalName(UnityEngine.Object o)
        {
            return (on && InfoOff(ref goalLog, goalField)) ? NameNotRead : o.name;
        }

        public static string TaskName(UnityEngine.Object o)
        {
            return (on && InfoOff(ref taskLog, taskField)) ? NameNotRead : o.name;
        }

        void OnDestroy()
        {
            on = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
