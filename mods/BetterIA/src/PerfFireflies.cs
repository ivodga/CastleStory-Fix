// Castle Story Fix - Better IA: lighter fireflies (Performance, host)
//
// Each firefly (waiting Bricktron, Firefly.Update) does every frame, on the host:
//  - while it looks for where to go (Undecided...): GetNearestBestNest, which builds two new lists (all the
//    crystals, then all the cauldrons of its faction: LuaStaticDriver.GetAllOfFaction(...).ToList()) and looks
//    in each one for its nest (GetComponentInChildren<FireflyNest>);
//  - when it circles a nest: IsAlien, which walks up its parent's hierarchy to find its side
//    (GetComponentInParent<AffiliationComponent>), like IsHome and GetParentFaction.
// All fireflies of the same faction therefore redo the same lists and the same searches in the same frame.
// Here: in these four functions only, these three calls go through a cache that lasts only one frame
// (Time.frameCount): the first firefly does the game's search, the next ones in the same frame reuse its
// result. The lists are also rebuilt if the number of objects tracked by the game changed in the frame (a crystal
// or a cauldron created or destroyed). The kept lists are only read by these functions (never changed), the
// walk, order, distances and choices stay the game's.
// Not done (and why):
//  - spacing out the nest search when there is none: the firefly would react up to 0.25 s later than in the game;
//  - only sending the "Luciole_Wander" sound parameter when it changes: it changes every frame (the firefly keeps
//    turning toward a new direction), there would be nothing to gain.
// Host only (these functions only run on the host); players receive the same movements.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using Brix.Game;
using Brix.Game.Components;
using Brix.Lua;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfFirefliesModule : MonoBehaviour
    {
        sealed class CachedList
        {
            internal LuaStaticDriver driver;
            internal Faction faction;

            internal List<LuaDriver> list;
        }

        static ConfigEntry<bool> active;
        static bool on;
        static Func<LuaStaticDriver, List<LuaDriver>> instancesOf;
        static int frame = -1;
        static readonly List<CachedList> lists = new List<CachedList>();
        static readonly Dictionary<Component, FireflyNest> nests = new Dictionary<Component, FireflyNest>(SameRef<Component>.Instance);
        static readonly Dictionary<Component, AffiliationComponent> sides = new Dictionary<Component, AffiliationComponent>(SameRef<Component>.Instance);
        static int replaced;

        static string failure;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            active.SettingChanged += (s, e) => { on = active.Value; Clear(); };
            harmony = new Harmony("castlestoryfix.betteria.perf.lucioles");
            try
            {
                instancesOf = Fields.Getter<LuaStaticDriver, List<LuaDriver>>("_allInstances");
                replaced = 0;
                failure = null;
                harmony.Patch(Fields.Need(typeof(Firefly), "GetNearestBestNest", new[] { typeof(Faction) }),
                    transpiler: new HarmonyMethod(typeof(PerfFirefliesModule), "NestTranspiler"));
                harmony.Patch(Fields.Need(typeof(Firefly), "IsAlien", Type.EmptyTypes),
                    transpiler: new HarmonyMethod(typeof(PerfFirefliesModule), "SideTranspiler"));
                harmony.Patch(Fields.Need(typeof(Firefly), "IsHome", Type.EmptyTypes),
                    transpiler: new HarmonyMethod(typeof(PerfFirefliesModule), "SideTranspiler"));
                harmony.Patch(Fields.Need(typeof(Firefly), "GetParentFaction", Type.EmptyTypes),
                    transpiler: new HarmonyMethod(typeof(PerfFirefliesModule), "SideTranspiler"));
                if (failure != null) throw new Exception(failure);
                if (replaced != 6) throw new Exception(replaced + " call(s) replaced, 6 expected");
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter fireflies: not hooked, game behaviour (" + e.GetBaseException().Message + ")");
            }
        }

        static bool IsGeneric(object operand, string name, Type arg)
        {
            MethodInfo m = operand as MethodInfo;
            if (m == null || m.Name != name || !m.IsGenericMethod || m.DeclaringType != typeof(Component)) return false;
            Type[] a = m.GetGenericArguments();
            return a.Length == 1 && a[0] == arg && m.GetParameters().Length == 0;
        }

        static void Replace(List<CodeInstruction> list, int i, MethodInfo with)
        {
            list[i].opcode = OpCodes.Call;
            list[i].operand = with;
        }

        // GetNearestBestNest: 2 x LuaStaticDriver.GetAllOfFaction(Faction), 1 x Component.GetComponentInChildren<FireflyNest>()
        static IEnumerable<CodeInstruction> NestTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo gaof = AccessTools.Method(typeof(LuaStaticDriver), "GetAllOfFaction", new[] { typeof(Faction) });
            MethodInfo factionList = AccessTools.Method(typeof(PerfFirefliesModule), "FactionList");
            MethodInfo nest = AccessTools.Method(typeof(PerfFirefliesModule), "NestOf");
            var list = new List<CodeInstruction>(instructions);
            var a = new List<int>(); var b = new List<int>();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].opcode != OpCodes.Callvirt && list[i].opcode != OpCodes.Call) continue;
                if (Equals(list[i].operand, gaof)) a.Add(i);
                else if (IsGeneric(list[i].operand, "GetComponentInChildren", typeof(FireflyNest))) b.Add(i);
            }
            if (a.Count != 2 || b.Count != 1)
            {
                failure = "GetNearestBestNest: " + a.Count + " GetAllOfFaction and " + b.Count + " GetComponentInChildren found, 2 and 1 expected";
                return list;
            }
            foreach (int i in a) Replace(list, i, factionList);
            foreach (int i in b) Replace(list, i, nest);
            replaced += 3;
            return list;
        }

        // IsAlien, IsHome, GetParentFaction: 1 x Component.GetComponentInParent<AffiliationComponent>() each
        static IEnumerable<CodeInstruction> SideTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo side = AccessTools.Method(typeof(PerfFirefliesModule), "SideOf");
            var list = new List<CodeInstruction>(instructions);
            var a = new List<int>();
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call)
                    && IsGeneric(list[i].operand, "GetComponentInParent", typeof(AffiliationComponent))) a.Add(i);
            if (a.Count != 1)
            {
                failure = (original != null ? original.Name : "?") + ": " + a.Count + " GetComponentInParent found, 1 expected";
                return list;
            }
            Replace(list, a[0], side);
            replaced++;
            return list;
        }

        static void Frame()
        {
            int f = Time.frameCount;
            if (f == frame) return;
            frame = f;
            Clear();
        }

        static void Clear()
        {
            lists.Clear();
            nests.Clear();
            sides.Clear();
        }

        // Same list as driver.GetAllOfFaction(faction), built once per frame (and rebuilt if the game added or
        // removed an object of this type in the frame).
        public static List<LuaDriver> FactionList(LuaStaticDriver driver, Faction faction)
        {
            if (!on || driver == null) return driver.GetAllOfFaction(faction);
            Frame();
            for (int i = 0; i < lists.Count; i++)
            {
                CachedList l = lists[i];
                if (!ReferenceEquals(l.driver, driver) || !ReferenceEquals(l.faction, faction)) continue;
                if (StillValid(instancesOf(driver), l.list, faction)) return l.list;
                lists.RemoveAt(i);
                break;
            }
            List<LuaDriver> r = driver.GetAllOfFaction(faction);
            lists.Add(new CachedList { driver = driver, faction = faction, list = r });
            return r;
        }

        // Is the kept list exactly the one the game would build now (same filter as GetAllOfFaction,
        // in the same order)? Allocation-free walk: objects added, removed, returned to the pool or that changed
        // side in the frame are seen, and the list is then rebuilt by the game.
        static bool StillValid(List<LuaDriver> all, List<LuaDriver> kept, Faction faction)
        {
            int j = 0;
            for (int i = 0; i < all.Count; i++)
            {
                LuaDriver x = all[i];
                if ((UnityEngine.Object)(object)x.faction != (UnityEngine.Object)(object)faction) continue;
                if (j >= kept.Count || !ReferenceEquals(kept[j], x)) return false;
                j++;
            }
            return j == kept.Count;
        }

        public static FireflyNest NestOf(Component c)
        {
            if (!on || c == null) return c.GetComponentInChildren<FireflyNest>();
            Frame();
            FireflyNest n;
            if (nests.TryGetValue(c, out n) && (ReferenceEquals(n, null) || n != null)) return n;
            n = c.GetComponentInChildren<FireflyNest>();
            nests[c] = n;
            return n;
        }

        public static AffiliationComponent SideOf(Component parent)
        {
            if (!on || parent == null) return parent.GetComponentInParent<AffiliationComponent>();
            Frame();
            AffiliationComponent a;
            if (sides.TryGetValue(parent, out a) && (ReferenceEquals(a, null) || a != null)) return a;
            a = parent.GetComponentInParent<AffiliationComponent>();
            sides[parent] = a;
            return a;
        }

        void OnDestroy()
        {
            on = false;
            Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
