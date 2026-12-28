// Castle Story Fix - Better IA: Lua value reserve at the right size (Performance)
//
// The game's Lua engine (MoonSharp modified by the developers) stores local variables and values shared
// between functions ("upvalues") in a global reserve: HeapAllocatedDynValue, two static arrays
// (_heapAllocatedDynValue: DynValue[], _refCount: int[]) allocated at once with 10,485,760 slots on first use
// (HEAP_SIZE), about 300 MB. A game never uses more than a few hundred thousand (measured:
// 756,722 at peak), but every garbage collection (Boehm GC, non-generational) walks the 300 MB.
// Slots are referred to by their index (ClosureRefValue.index, LocalScope) and only read or written by
// HeapAllocatedDynValue's methods, which read the static field again on every access. A new slot is taken
// from the stack of freed slots, otherwise at _size (then _size + 1), under the _emptySlots lock.
// Here:
//  - at startup, both arrays are replaced, under this lock, by arrays of 1,048,576 slots (or more
//    if already needed) that take over identically every slot in use: same indexes, same values,
//    same counters (checked: no slot beyond is in use);
//  - the two Allocate methods that take a new slot (_size) check, only at that moment and always under
//    the lock, that the slot exists; otherwise the reserve is doubled (copy of every slot, same indexes).
//    The original game crashed beyond 10,485,760 slots.
// No access to an existing slot is changed (Get, Set, counters: game code, no added cost).
// Threads: Lua only runs on the main thread (only Assembly-CSharp-firstpass uses MoonSharp, and
// none of its threads call it); the only other thread that touches the reserve is the finalizer thread (Closure and
// Script free their slots through DecreaseReferenceCount), always under the same lock as the growth.
// Covered by the "Optimizations" setting; installed at startup or with the Mods menu's Refresh button.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLuaReserveModule : MonoBehaviour
    {
        const int InitialCapacity = 1 << 20;

        static ConfigEntry<bool> active;
        static FieldInfo valuesField, countsField, sizeField, slotsField;
        static int capacity = int.MaxValue; // copy of the current size of both arrays (read under the lock)
        static long elementBytes;
        // Log messages prepared under the reserve's lock and written afterwards (main thread): nothing external
        // (log listeners) is called while a new slot is being taken.
        static string pendingLog;
        static bool replacing; // true as soon as Shrink starts replacing the arrays (no way back)
        Harmony harmony;

        void Update()
        {
            FlushLog();
        }

        static void FlushLog()
        {
            string m = pendingLog;
            if (m == null) return;
            pendingLog = null;
            try { BetterIAPlugin.Log.LogInfo(m); } catch { }
        }

        void Awake()
        {
            active = ModSettings.Perf;
            Refresh();
        }

        // End of Awake and "Refresh" button (outside a game): installed as soon as the optimizations are on. Never
        // removed (see below: the reduced reserve must always be able to grow). Nothing in a game.
        internal void Refresh()
        {
            if (!active.Value || harmony != null) return;
            harmony = new Harmony("castlestoryfix.betteria.perf.reservelua");
            try
            {
                Install(harmony);
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Lua value reserve resized: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // No removal when the mod is turned off (no OnDestroy): the reduced reserve must always be able to grow,
        // so the patch stays active until the game exits (it does nothing else than grow the reserve when needed).

        // Full installation (also used by the out-of-game test). Exception = nothing is changed.
        public static void Install(Harmony h)
        {
            Type heap = typeof(HeapAllocatedDynValue);
            valuesField = AccessTools.Field(heap, "_heapAllocatedDynValue");
            countsField = AccessTools.Field(heap, "_refCount");
            sizeField = AccessTools.Field(heap, "_size");
            slotsField = AccessTools.Field(heap, "_emptySlots");
            if (valuesField == null || countsField == null || sizeField == null || slotsField == null
                || !valuesField.IsStatic || !countsField.IsStatic || !sizeField.IsStatic || !slotsField.IsStatic
                || valuesField.FieldType != typeof(DynValue[]) || countsField.FieldType != typeof(int[])
                || sizeField.FieldType != typeof(int) || slotsField.FieldType != typeof(Stack<int>))
                throw new Exception("Lua engine differs from the expected one");
            elementBytes = SizeOfDynValue() + 4;

            MethodInfo a0 = AccessTools.Method(heap, "Allocate", Type.EmptyTypes);
            MethodInfo a1 = AccessTools.Method(heap, "Allocate", new[] { typeof(int[]) });
            if (a0 == null || a1 == null || a0.ReturnType != typeof(int)) throw new Exception("Allocate not found");
            // already hooked (mod reloaded from the Mods menu): the installation is kept in place
            foreach (MethodInfo m in new[] { a0, a1 })
            {
                Patches info = Harmony.GetPatchInfo(m);
                if (info != null && info.Owners.Contains(h.Id))
                {
                    BetterIAPlugin.Log.LogInfo("Lua value reserve resized: already in place");
                    return;
                }
            }

            object gate = slotsField.GetValue(null); // makes the game create the reserve if needed
            if (gate == null) throw new Exception("Lua reserve missing");
            lock (gate)
            {
                DynValue[] v = (DynValue[])valuesField.GetValue(null);
                int[] c = (int[])countsField.GetValue(null);
                capacity = Math.Min(v.Length, c.Length);
            }

            var tr = new HarmonyMethod(typeof(PerfLuaReserveModule), "Transpiler");
            try
            {
                h.Patch(a0, transpiler: tr);
                h.Patch(a1, transpiler: tr);
                Shrink(gate);
            }
            catch
            {
                if (replacing)
                {
                    // the reserve has (maybe partly) changed: the patches stay, they only grow it when needed
                    lock (gate)
                    {
                        capacity = Math.Min(((DynValue[])valuesField.GetValue(null)).Length, ((int[])countsField.GetValue(null)).Length);
                    }
                    pendingLog = null;
                    throw;
                }
                // exact return to the game: patches removed, original reserve (Shrink only changes it last, in one go)
                try { h.Unpatch(a0, HarmonyPatchType.Transpiler, h.Id); } catch { }
                try { h.Unpatch(a1, HarmonyPatchType.Transpiler, h.Id); } catch { }
                capacity = int.MaxValue;
                pendingLog = null;
                throw;
            }
            FlushLog();
        }

        // Size of a DynValue slot (struct: double + object + int + enum), for the log message only.
        // NEVER emit OpCodes.Sizeof in a DynamicMethod: Unity 5.6's Mono cannot read this token
        // (mono_class_get_full -> g_assert_not_reached -> abort, the game stopped at launch without a trace).
        static long SizeOfDynValue()
        {
            return IntPtr.Size == 8 ? 24 : 20;
        }

        // Replaces both arrays with smaller arrays keeping every slot in use.
        static void Shrink(object gate)
        {
            lock (gate)
            {
                DynValue[] v = (DynValue[])valuesField.GetValue(null);
                int[] c = (int[])countsField.GetValue(null);
                int size = (int)sizeField.GetValue(null);
                int old = Math.Min(v.Length, c.Length);
                long target = InitialCapacity;
                while (target < (long)size * 2) target *= 2;
                if (target >= old)
                {
                    pendingLog = "Lua value reserve resized: ready (reserve already at " + old + " slots, nothing to reduce)";
                    return;
                }
                int n = (int)target;
                // proof that nothing is lost: no slot beyond the new size is in use
                if (size > n) throw new Exception("reserve already too full");
                for (int i = n; i < c.Length; i++)
                    if (c[i] != 0) throw new Exception("slot " + i + " in use beyond the new size");
                // nor a freed slot beyond (Allocate would take it again without going through Ensure)
                foreach (int e in (Stack<int>)slotsField.GetValue(null))
                    if (e < 0 || e >= size) throw new Exception("free slot " + e + " outside the taken slots");
                var nv = new DynValue[n];
                var nc = new int[n];
                Array.Copy(v, nv, n);
                Array.Copy(c, nc, n);
                replacing = true;
                countsField.SetValue(null, nc);
                valuesField.SetValue(null, nv);
                capacity = n;
                long gained = (long)(old - n) * elementBytes;
                pendingLog = "Lua value reserve resized: " + old + " -> " + n + " slots (" + size + " already taken), "
                    + (gained / 1048576) + " MB less to walk at every garbage collection";
            }
        }

        // In Allocate() and Allocate(int[]): "ldsfld _size ; dup ; ldc.i4.1 ; add ; stsfld _size" (new slot)
        // becomes "ldsfld _size ; call Ensure ; dup ; ...": Ensure returns the same index after making sure it exists.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            MethodInfo ensure = AccessTools.Method(typeof(PerfLuaReserveModule), "Ensure");
            int found = 0;
            for (int i = 0; i + 4 < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Ldsfld && Equals(list[i].operand, sizeField)
                    && list[i + 1].opcode == OpCodes.Dup
                    && list[i + 2].opcode == OpCodes.Ldc_I4_1
                    && list[i + 3].opcode == OpCodes.Add
                    && list[i + 4].opcode == OpCodes.Stsfld && Equals(list[i + 4].operand, sizeField))
                {
                    list.Insert(i + 1, new CodeInstruction(OpCodes.Call, ensure));
                    found++;
                    i += 5;
                }
            }
            if (found != 1) throw new Exception("new slot taking not found (" + found + ")");
            return list;
        }

        // Called under the reserve's lock, only when a new slot is taken.
        public static int Ensure(int index)
        {
            if (index >= capacity) Grow(index);
            return index;
        }

        static void Grow(int index)
        {
            try
            {
                DynValue[] v = (DynValue[])valuesField.GetValue(null);
                int[] c = (int[])countsField.GetValue(null);
                int len = Math.Min(v.Length, c.Length);
                if (index < len) { capacity = len; return; }
                long target = Math.Max((long)len, 1024);
                while (target <= index) target *= 2;
                if (target > int.MaxValue) target = int.MaxValue;
                int n = (int)target;
                var nv = new DynValue[n];
                var nc = new int[n];
                Array.Copy(v, nv, v.Length);
                Array.Copy(c, nc, c.Length);
                countsField.SetValue(null, nc);
                valuesField.SetValue(null, nv);
                capacity = n;
                pendingLog = "Lua value reserve grown: " + len + " -> " + n + " slots";
            }
            catch (Exception e)
            {
                // the game takes back its original behaviour for this slot (overflow error)
                pendingLog = "Lua value reserve: cannot grow (" + e.Message + ")";
            }
        }
    }
}
