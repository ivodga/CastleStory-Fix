// Castle Story Fix - Better IA : blueprint and block outlines without a lost mesh (Performance)
//
// Highlight.CombinedMeshFromChildren (Brix/Game/Components/Highlight.cs:88-115) does, for each hovered blueprint
// outline and each hovered block cell in blueprint mode: filter.mesh = new Mesh() + CombineMeshes. The mesh this same
// call created the previous time for that MeshFilter (outline object recycled by the pool) is never destroyed: it stays
// in native memory until the next scene change.
// Here: right after the game's call, the mesh it just replaced is destroyed, ONLY if it was created by this same
// method (tracked by InstanceID). The prefab's original mesh is never tracked, so never touched. Nobody else keeps these
// meshes: Highlight's meshFilter field is only read in Highlight.cs, Highlighter reads no mesh, no mod patches
// Highlight; the pool creates its objects from the prefab (AbstractGameObjectPool: Factory.Instantiate(AssetKey)),
// never by copying a live outline.
// An outline recycled for a simple cell (HighlightPosition) keeps its old mesh, as in the game.
// Same display; local, no network effect. Setting off: nothing tracked or destroyed (original game).
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Game.Components;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfOutlinesModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static bool on;
        Harmony harmony;

        // meshes created by CombinedMeshFromChildren and still assigned to their MeshFilter
        static readonly HashSet<int> created = new HashSet<int>();
        // state between prefix and postfix (main thread, the method does not call itself)
        static bool tracked;
        static Mesh previous;
        static int previousId;

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            harmony = new Harmony("castlestoryfix.betteria.perf.contours");
            try
            {
                harmony.Patch(Fields.Need(typeof(Highlight), "CombinedMeshFromChildren", new[] { typeof(MeshFilter), typeof(GameObject) }),
                    prefix: new HarmonyMethod(typeof(PerfOutlinesModule), "Before"),
                    postfix: new HarmonyMethod(typeof(PerfOutlinesModule), "After"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Outlines without a lost mesh: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        void Update()
        {
            on = active != null && active.Value;
        }

        static void Before(MeshFilter filter)
        {
            tracked = false;
            previous = null;
            previousId = 0;
            try
            {
                if (!on || (object)filter == null) return;
                Mesh m = filter.sharedMesh;
                previous = m;
                previousId = (object)m == null ? 0 : m.GetInstanceID();
                tracked = true;
            }
            catch (Exception) { tracked = false; previous = null; previousId = 0; }
        }

        // Not called if the game throws: the new mesh then stays untracked (as in the game).
        static void After(MeshFilter filter)
        {
            if (!tracked) return;
            Mesh old = previous;
            int oldId = previousId;
            tracked = false;
            previous = null;
            previousId = 0;
            try
            {
                Mesh cur = filter.sharedMesh;
                int curId = (object)cur == null ? 0 : cur.GetInstanceID();
                if (curId == oldId) return;
                if (oldId != 0 && created.Remove(oldId) && old != null) Destroy(old);
                if (curId != 0) created.Add(curId);
            }
            catch (Exception e) { BetterIAPlugin.Log.LogWarning("Outlines without a lost mesh: " + e.Message); }
        }

        void OnDestroy()
        {
            on = false;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            created.Clear();
            previous = null;
        }
    }
}
