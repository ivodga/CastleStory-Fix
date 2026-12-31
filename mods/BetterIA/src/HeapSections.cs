// Castle Story Fix - Better IA : heap table diagnostic (1.42.0, read only)
//
// Crash of 31/12/2026 after 1h40 in the Workshop: « Fatal error in gc: Too many heap sections ». In mono.dll (Unity 5.6,
// Boehm GC, 64-bit), every block of memory the collector takes from Windows (GC_win32_get_mem, VirtualAlloc) is written
// in a fixed table of 4096 entries (GC_heap_bases, counter at 0x266d20, check "cmp rcx, 0x1000" at 0x15d383); the heap
// sections have a table of the same size (GC_n_heap_sects at 0x266bc0, check at 0x1568be). The table fills when the
// heap itself grows very large: heap growths are blocks of 16 MB at most and the collector's bookkeeping takes pieces of
// 256 KB (one per ~9 MB of heap), so ~175 entries per GB of heap. That crash's report shows ~30 GB of address space used
// and the system's commit limit almost reached: a heap of tens of GB, i.e. a memory leak (the Workshop), not a limit to
// raise. The real fixes are in the code that leaks; this module only measures how close a session gets.
// What it does: reads the two counters (nothing is written in mono.dll), after checking the code that uses them byte for
// byte (RIP-relative addresses and the 4096 limit read from the code itself; any difference: inactive). Logged at
// startup, on every collection wanted by the mod (GcPause.HeapText), and once a minute a line every 256 new entries
// (warning beyond 3/4 of the table).
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace CastleStoryFix
{
    internal static class HeapSections
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetModuleHandleA(string name);

        const long RvaSects = 0x266bc0, RvaBases = 0x266d20;
        const long SectsCheckAt = 0x1568be;  // cmp qword ptr [GC_n_heap_sects], 0x1000   (48 81 3d disp32 imm32)
        const long BasesReadAt = 0x15d37c;   // mov rcx, qword ptr [GC_n_heap_bases]        (48 8b 0d disp32)
        const long BasesCheckAt = 0x15d383;  // cmp rcx, 0x1000                              (48 81 f9 imm32)

        static IntPtr sects = IntPtr.Zero, bases = IntPtr.Zero;
        static int limit;
        static long lastLogged = -1;
        static float nextCheck;

        // opcode [rip+disp32] at RVA at, instruction of length len, must target RVA target
        static bool Rip(long b, long at, byte[] op, int len, long target)
        {
            IntPtr p = new IntPtr(b + at);
            for (int i = 0; i < op.Length; i++) if (Marshal.ReadByte(p, i) != op[i]) return false;
            return at + len + Marshal.ReadInt32(p, op.Length) == target;
        }

        internal static void Init()
        {
            try
            {
                if (IntPtr.Size != 8) return;
                IntPtr mod = GetModuleHandleA("mono.dll");
                if (mod == IntPtr.Zero) { BetterIAPlugin.Log.LogWarning("Heap table: mono.dll not found, not measured"); return; }
                long b = mod.ToInt64();
                bool ok = Rip(b, SectsCheckAt, new byte[] { 0x48, 0x81, 0x3D }, 11, RvaSects)
                    && Rip(b, BasesReadAt, new byte[] { 0x48, 0x8B, 0x0D }, 7, RvaBases)
                    && Marshal.ReadByte(new IntPtr(b + BasesCheckAt)) == 0x48 && Marshal.ReadByte(new IntPtr(b + BasesCheckAt + 1)) == 0x81
                    && Marshal.ReadByte(new IntPtr(b + BasesCheckAt + 2)) == 0xF9;
                int a = ok ? Marshal.ReadInt32(new IntPtr(b + SectsCheckAt + 7)) : 0;
                if (!ok || a <= 0 || a != Marshal.ReadInt32(new IntPtr(b + BasesCheckAt + 3)))
                { BetterIAPlugin.Log.LogWarning("Heap table: unknown mono.dll version, not measured"); return; }
                limit = a;
                sects = new IntPtr(b + RvaSects);
                bases = new IntPtr(b + RvaBases);
                BetterIAPlugin.Log.LogInfo("Heap table: " + Text() + " (the game aborts with \"Too many heap sections\" when it is full)");
            }
            catch (Exception e) { bases = IntPtr.Zero; BetterIAPlugin.Log.LogWarning("Heap table: not measured (" + e.Message + ")"); }
        }

        // "heap sections 123, memory blocks taken from Windows 456 of 4096"
        internal static string Text()
        {
            if (bases == IntPtr.Zero) return "";
            try { return "heap sections " + Marshal.ReadInt64(sects) + ", memory blocks taken from Windows " + Marshal.ReadInt64(bases) + " of " + limit; }
            catch { bases = IntPtr.Zero; return ""; }
        }

        // GcPause.Update: one counter read a minute; a line every 256 new blocks (warning beyond 3/4 of the table)
        internal static void Tick()
        {
            if (bases == IntPtr.Zero) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextCheck) return;
            nextCheck = now + 60f;
            long n = Marshal.ReadInt64(bases);
            if (lastLogged < 0) { lastLogged = n; return; }
            if (n < lastLogged + 256) return;
            lastLogged = n;
            if (n * 4 >= limit * 3L) BetterIAPlugin.Log.LogWarning("Memory: " + Text() + ", the heap keeps growing (a leak?)");
            else BetterIAPlugin.Log.LogInfo("Memory: " + Text());
        }
    }
}
