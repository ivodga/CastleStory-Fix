// Castle Story Fix - Better IA: descriptions of UI values freed after building (Performance)
//
// Each described value of a Lua UI element (p.SetWidgetHandle(Widgets.X, Handles.Y, function, once)) is
// a Lua description table (LuiBuilder.HandleLui: Name, _debugName, Id, LiveValue = the function, LiveValueIsOnce)
// stored in the element's "Handles" table. When a menu is built (LuaMenu.ScanMenuTable ->
// LuiBuilder.ScanAt.WidgetHandles), the C# copies each function into the element's C# object (LuaWidget._h, and the
// value computed once into _hOnce); only that object is used afterwards (refreshes, clicks). Measured in a
// game: 98,068 live descriptions (about 1 KB and a dozen objects each), all walked again by every
// garbage collection.
// Who reads "Handles" again (decompiled game C#, game Lua, Lua and C# of our mods):
//  - ScanAt.WidgetHandles (building, reloading a menu: Reload, ReloadSelf, LoadMenuTable, language change
//    and options all go through ScanMenuTable). For an element whose C# object is still registered
//    (LuiBuilder.WidgetMap, never cleared except by MapHelper.RemoveAllAtScript), the game takes the SAME LuaWidget
//    (Apply.Widget.New only creates if missing) and Lua_ClearAllHandles does nothing: reading the descriptions again
//    only rewrites the same functions into _h (and does not recompute a "once" value already in _hOnce).
//    An empty table therefore gives exactly the same element, and a description added later by
//    SetWidgetHandle (stored in the new table) is applied as in the game.
//  - HasWidgetsLuiExtensions.SetWidgetHandle: reads the "Handles" table to add or replace a description:
//    the table is kept (emptied), it adds to it as before.
//  - LuiBuilder.Log (DoLog, never on); HasHandlesLuiExtensions.GetHandles and LuiBuilder.PasteTo: called by
//    nobody. No Lua code (game, mods) reads .Widgets or .Handles of a panel.
//  - Only case where a reread would create a NEW LuaWidget: after MapHelper.RemoveAllAtScript on a Lua engine
//    that stays alive (LuaMenuComponent.DropScript of a menu loaded by LoadMenuFromClosure, e.g. GS_Scoreboard and
//    GS_Modal of the game modes). Right before, the emptied descriptions of this engine's elements are restored
//    identically from the LuaWidget (same name, same function, same "once", same order, descriptions added
//    since kept). Engine stopped afterwards (owner DropScript, dead engine): nothing to restore.
// A table is only emptied if it matches the LuaWidget exactly (each description = a function of _h, same
// "once" flag as _hOnce, as many descriptions as functions), otherwise it is left as is.
// Covered by the "Optimizations" setting; turned off during a game, all emptied descriptions are restored,
// then the exact original game.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Brix.UI.Builder.Lui;
using Brix.UI.Builder.Menu;
using Brix.UI.Builder.Menu.Component;
using Brix.UI.Builder.Widget;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLuaDescriptionsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        Harmony harmony;

        static FieldInfo fH, fHOnce, fMap, fOwner, fScript;
        static readonly Dictionary<string, Type> typeOf = new Dictionary<string, Type>();
        static readonly Dictionary<Type, string> nameOf = new Dictionary<Type, string>();

        sealed class RefEqT : IEqualityComparer<Table>
        {
            public bool Equals(Table a, Table b) { return ReferenceEquals(a, b); }
            public int GetHashCode(Table o) { return RuntimeHelpers.GetHashCode(o); }
        }
        static readonly HashSet<Table> emptied = new HashSet<Table>(new RefEqT());
        static readonly HashSet<Type> seen = new HashSet<Type>();
        static bool killed;    // DropScript of an engine about to be stopped
        static long nEmptied, nDescriptions, nRestored;
        static int nLog;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.descriptions");
            try
            {
                fH = AccessTools.Field(typeof(LuaWidget), "_h");
                fHOnce = AccessTools.Field(typeof(LuaWidget), "_hOnce");
                fMap = AccessTools.Field(typeof(LuaWidget), "HandleNameTypeMap");
                fOwner = AccessTools.Field(typeof(LuaMenuComponent), "_isOwnerScriptOwner");
                fScript = AccessTools.Field(typeof(LuaMenuComponent), "_ownerScript");
                if (fH == null || fHOnce == null || fMap == null || fOwner == null || fScript == null)
                    throw new Exception("LuaWidget or LuaMenuComponent fields not found");
                if (LuiBuilder.WidgetMap == null) throw new Exception("LuiBuilder.WidgetMap not found");

                // restoring first: it must exist before a single table is emptied
                harmony.Patch(Fields.Need(typeof(LuaMenuComponent), "DropScript", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "DropPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "DropFinalizer"));
                // engine killed elsewhere than by DropScript (game mode left): IsAlive is still true during
                // OnScriptKilled; nothing to restore, the engine destroys its tables right after
                harmony.Patch(Fields.Need(typeof(LuaMenuComponent), "_OnScriptKilled", new[] { typeof(Script) }),
                    prefix: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "KilledPrefix"),
                    finalizer: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "DropFinalizer"));
                harmony.Patch(Fields.Need(typeof(LuiBuilder.MapHelper), "RemoveAllAtScript", new[] { typeof(Script) }),
                    prefix: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "RemovePrefix"));
                harmony.Patch(Fields.Need(typeof(LuiBuilder.ScanAt), "WidgetHandles"),
                    postfix: new HarmonyMethod(typeof(PerfLuaDescriptionsModule), "HandlesPostfix"));
                active.SettingChanged += (s, e) => { if (!active.Value) RestoreAll(); };
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Menu descriptions freed after building: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static bool LoadMap()
        {
            if (typeOf.Count != 0) return true;
            Dictionary<string, Type> m = fMap.GetValue(null) as Dictionary<string, Type>;
            if (m == null || m.Count == 0) return false;
            foreach (KeyValuePair<string, Type> kv in m)
            {
                typeOf[kv.Key] = kv.Value;
                if (!nameOf.ContainsKey(kv.Value)) nameOf[kv.Value] = kv.Key;
            }
            return true;
        }

        // ScanAt.WidgetHandles: the descriptions were just copied into the LuaWidget
        static void HandlesPostfix(Table tWidget)
        {
            try
            {
                if (active == null || !active.Value || !LuiBuilder.DoApply || tWidget == null) return;
                IWidget w;
                if (!LuiBuilder.WidgetMap.TryGetValue(tWidget, out w) || w == null || w.GetType() != typeof(LuaWidget)) return;
                Table ht = tWidget.Get("Handles").Table;
                if (ht == null || !LoadMap()) return;
                Dictionary<Type, Closure> h = fH.GetValue(w) as Dictionary<Type, Closure>;
                Dictionary<Type, DynValue> once = fHOnce.GetValue(w) as Dictionary<Type, DynValue>;
                if (h == null || once == null) return;
                int n = 0;
                seen.Clear();
                foreach (TablePair pair in ht.Pairs)
                {
                    n++;
                    Table th = pair.Value.Table;
                    if (th == null) return; // the game would have skipped it: unexpected shape, left alone
                    string name = th.Get("Name").String;
                    Type ty;
                    if (name == null || !typeOf.TryGetValue(name, out ty) || !seen.Add(ty)) return;
                    Closure c = th.Get("LiveValue").Function;
                    Closure ch;
                    if (c == null || !h.TryGetValue(ty, out ch) || !ReferenceEquals(c, ch)) return;
                    DynValue dOnce = th.Get("LiveValueIsOnce");
                    bool isOnce = dOnce.Type == DataType.Boolean && dOnce.Boolean; // same test as LuaWidget.Lua_SetHandle
                    if (isOnce != once.ContainsKey(ty)) return;
                }
                if (n == 0 || n != h.Count) return;
                tWidget.Set("Handles", DynValue.NewTable(new Table(tWidget.OwnerScript)));
                emptied.Add(tWidget);
                nEmptied++;
                nDescriptions += n;
                if (nLog < 3 && nEmptied % 5000 == 0)
                {
                    nLog++;
                    BetterIAPlugin.Log.LogInfo("Menu descriptions freed: " + nDescriptions + " description(s) of " + nEmptied + " element(s)");
                }
            }
            catch { }
        }

        // LuaMenuComponent.DropScript: will the engine be stopped right after?
        static void DropPrefix(object __instance, out bool __state)
        {
            __state = killed;
            try { killed = (bool)fOwner.GetValue(__instance) && fScript.GetValue(__instance) != null; } catch { killed = false; }
        }

        static void KilledPrefix(out bool __state)
        {
            __state = killed;
            killed = true;
        }

        static Exception DropFinalizer(Exception __exception, bool __state)
        {
            killed = __state;
            return __exception;
        }

        // MapHelper.RemoveAllAtScript: this engine's elements are about to lose their LuaWidget; their descriptions are restored.
        static void RemovePrefix(Script s)
        {
            if (emptied.Count == 0) return;
            try
            {
                List<Table> removed = null;
                foreach (Table t in emptied)
                {
                    bool dead;
                    try { dead = !t.isAlive || t.OwnerScript == null || !t.OwnerScript.IsAlive; } catch { dead = true; }
                    if (dead || t.OwnerScript == s) // same choice as RemoveAllScriptTablesAtMap
                    {
                        if (removed == null) removed = new List<Table>();
                        removed.Add(t);
                    }
                }
                if (removed == null) return;
                bool restore = !killed && s != null && s.IsAlive;
                foreach (Table t in removed)
                {
                    emptied.Remove(t);
                    if (restore && t.OwnerScript == s) Restore(t);
                }
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Menu descriptions: restore failed (" + e.Message + ")");
            }
        }

        // Setting off: everything that was emptied is restored.
        static void RestoreAll()
        {
            try
            {
                int n = 0;
                foreach (Table t in emptied)
                {
                    bool alive;
                    try { alive = t.isAlive && t.OwnerScript != null && t.OwnerScript.IsAlive; } catch { alive = false; }
                    if (alive) { Restore(t); n++; }
                }
                emptied.Clear();
                BetterIAPlugin.Log.LogInfo("Menu descriptions: " + n + " element(s) restored as in the game");
            }
            catch (Exception e)
            {
                emptied.Clear();
                BetterIAPlugin.Log.LogWarning("Menu descriptions: restore failed (" + e.Message + ")");
            }
        }

        // Rebuilds the "Handles" table as the game would have it: original descriptions in _h order (order
        // of the first build), those added or replaced since by SetWidgetHandle in their place.
        static void Restore(Table tWidget)
        {
            try
            {
                IWidget w;
                if (!LuiBuilder.WidgetMap.TryGetValue(tWidget, out w) || w == null || w.GetType() != typeof(LuaWidget)) return;
                Dictionary<Type, Closure> h = fH.GetValue(w) as Dictionary<Type, Closure>;
                Dictionary<Type, DynValue> once = fHOnce.GetValue(w) as Dictionary<Type, DynValue>;
                if (h == null || once == null) return;
                Script sc = tWidget.OwnerScript;
                Table cur = tWidget.Get("Handles").Table;
                Table neu = new Table(sc);
                foreach (KeyValuePair<Type, Closure> kv in h)
                {
                    string name;
                    if (!nameOf.TryGetValue(kv.Key, out name)) continue;
                    DynValue existing = cur != null ? cur.Get(name) : DynValue.Nil;
                    if (!existing.IsNil()) { neu.Set(name, existing); continue; }
                    LuiBuilder.HandleLui hl = new LuiBuilder.HandleLui(sc, name, string.Empty);
                    hl.T.Set("LiveValue", DynValue.NewClosure(kv.Value));
                    hl.T.Set("LiveValueIsOnce", once.ContainsKey(kv.Key) ? DynValue.True : DynValue.False);
                    neu.Set(name, DynValue.NewTable(hl.T));
                }
                if (cur != null)
                    foreach (TablePair pair in cur.Pairs)
                        if (neu.Get(pair.Key).IsNil()) neu.Set(pair.Key, pair.Value);
                tWidget.Set("Handles", DynValue.NewTable(neu));
                nRestored++;
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Menu descriptions: element not restored (" + e.Message + ")");
            }
        }

        void OnDestroy()
        {
            // mod unloaded: the game gets its descriptions back
            try { RestoreAll(); } catch { }
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
