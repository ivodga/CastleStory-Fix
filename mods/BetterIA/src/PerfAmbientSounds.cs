// Castle Story Fix - Better IA: ambient sound zones recomputed when the camera moves (Performance)
//
// Several times per second, the ambient sound manager (EnvironmentSoundManager.BrixSlowUpdate) walks
// every 16-block cell within 200 m of the camera (~17,500 lookups), switches off every lit tree and pyrite
// sound zone, keeps the 20 best of each kind, then switches them back on (SetActive), before
// updating the distance to the island (audio parameter). Measured: 1 to 4 ms per pass.
// Here, without changing what is heard:
//  - the scan is only redone if the camera moved (the slightest position difference), if trees or
//    pyrite changed (the game then does its full pass, as before), after the zones are created (start of the
//    game), if a manager setting changed, or after 1 s at the latest. The choice of zones only depends on
//    the camera position, these settings and the existing zones: skipped, it would have given exactly the
//    same zones. Redone, it follows the same scan and the same sort as the game;
//  - only the zones that change state are switched off or on (the game also switched off and on those that
//    stay on, with no sound effect: these objects play nothing when switched on or off);
//  - the distance to the island and its audio parameter are updated on every pass, as before.
// Local sound only: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Audio;
using Brix.Audio.Environment;
using Brix.Engine;
using Brix.Util;
using Brix.Utils.Collections;
using HarmonyLib;
using UnityEngine;
using RegionData = Brix.Audio.Environment.EnvironmentSoundManager.RegionData;

namespace CastleStoryFix
{
    public class PerfAmbientSoundsModule : MonoBehaviour
    {
        const float MaxInterval = 1f;     // s (safety: the result would be the same anyway)

        static ConfigEntry<bool> active;
        static Func<EnvironmentSoundManager, bool> initializedOf;
        static Func<EnvironmentSoundManager, List<XYZ>> dirtyTreesOf, dirtyPyritesOf;
        static Func<EnvironmentSoundManager, List<RegionData>> treesOf, pyritesOf;
        static Func<EnvironmentSoundManager, Dictionary<XYZ, HashSet<UnionRegion<RegionData>>>> mvDicoOf;
        delegate void KeepBest(EnvironmentSoundManager m, List<RegionData> regions, int count);
        delegate void SlowIsland(EnvironmentSoundManager m);
        static KeepBest keepBest;
        static SlowIsland slowIsland;

        static EnvironmentSoundManager lastManager;
        static Vector3 lastPos;
        static float lastScan, lastRadius, lastMix;
        static int lastMaxCount;
        static bool force = true;
        static readonly List<RegionData> previous = new List<RegionData>();
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.sonsambiance");
            try
            {
                initializedOf = Fields.Getter<EnvironmentSoundManager, bool>("_initialized");
                dirtyTreesOf = Fields.Getter<EnvironmentSoundManager, List<XYZ>>("_dirtyTreeVoxels");
                dirtyPyritesOf = Fields.Getter<EnvironmentSoundManager, List<XYZ>>("_dirtyPyriteVoxels");
                treesOf = Fields.Getter<EnvironmentSoundManager, List<RegionData>>("_enabledTreeRegions");
                pyritesOf = Fields.Getter<EnvironmentSoundManager, List<RegionData>>("_enabledPyriteRegions");
                mvDicoOf = Fields.Getter<EnvironmentSoundManager, Dictionary<XYZ, HashSet<UnionRegion<RegionData>>>>("_mvDico");
                keepBest = Fields.Method<KeepBest>(typeof(EnvironmentSoundManager), "KeepBestCandidates", new[] { typeof(List<RegionData>), typeof(int) });
                slowIsland = Fields.Method<SlowIsland>(typeof(EnvironmentSoundManager), "SlowUpdateIslandDistance", Type.EmptyTypes);
                harmony.Patch(Fields.Need(typeof(EnvironmentSoundManager), "InitAll", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(PerfAmbientSoundsModule), "InitPostfix"));
                harmony.Patch(Fields.Need(typeof(EnvironmentSoundManager), "BrixSlowUpdate", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfAmbientSoundsModule), "SlowPrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter ambient sounds: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static void InitPostfix()
        {
            force = true;
        }

        static bool SlowPrefix(EnvironmentSoundManager __instance)
        {
            if (active == null || !active.Value || __instance == null) { force = true; return true; }
            if (!initializedOf(__instance)) return false; // the game does nothing either
            List<XYZ> dt = dirtyTreesOf(__instance), dp = dirtyPyritesOf(__instance);
            if ((dt != null && dt.Count > 0) || (dp != null && dp.Count > 0))
            {
                // trees or pyrite changed: full game pass (zones rebuilt, scan, switching on); the next pass
                // also redoes the scan (same result, and correct even if the game's failed halfway)
                force = true;
                return true;
            }
            List<RegionData> trees = treesOf(__instance), pyrites = pyritesOf(__instance);
            Dictionary<XYZ, HashSet<UnionRegion<RegionData>>> dico = mvDicoOf(__instance);
            if (trees == null || pyrites == null || dico == null) { force = true; return true; }

            Vector3 position = __instance.Focus.position;
            float now = Time.realtimeSinceStartup;
            // exact comparison, component by component (not Vector3's approximate equality)
            bool moved = position.x != lastPos.x || position.y != lastPos.y || position.z != lastPos.z;
            bool settings = __instance.MaxRadius != lastRadius || __instance.MaxVisibleCount != lastMaxCount || __instance.DistanceVsQuantity != lastMix;
            if (force || moved || settings || !ReferenceEquals(lastManager, __instance) || now - lastScan >= MaxInterval)
            {
                force = true; // if the scan fails, the next one will be redone
                Scan(__instance, position, trees, pyrites, dico);
                lastManager = __instance;
                lastPos = position;
                lastScan = now;
                lastRadius = __instance.MaxRadius;
                lastMaxCount = __instance.MaxVisibleCount;
                lastMix = __instance.DistanceVsQuantity;
                force = false;
            }
            slowIsland(__instance);
            SoundEngine.SetParam("ENV_Island_Distance", __instance.DistanceToIsland(), __instance.gameObject);
            return false;
        }

        // Same scan and same sort as the game; only the switching is done on the differences.
        static void Scan(EnvironmentSoundManager m, Vector3 position, List<RegionData> trees, List<RegionData> pyrites,
            Dictionary<XYZ, HashSet<UnionRegion<RegionData>>> dico)
        {
            previous.Clear();
            for (int i = 0; i < trees.Count; i++) previous.Add(trees[i]);
            for (int i = 0; i < pyrites.Count; i++) previous.Add(pyrites[i]);
            try
            {
                Vector3 vector = Vector3.one * m.MaxRadius;
                XYZ cell = XYZ.one * 16;
                XYZ min = XYZ.Div(XYZ.Floor(position - vector), cell);
                XYZ max = XYZ.Div(XYZ.Ceil(position + vector), cell);
                trees.Clear();
                pyrites.Clear();
                Calcule.VolumeEnumerator e = Calcule.VolumeBetween(min, max).GetEnumerator();
                try
                {
                    while (e.MoveNext())
                    {
                        HashSet<UnionRegion<RegionData>> set;
                        if (!dico.TryGetValue(e.Current, out set) || set == null) continue;
                        foreach (UnionRegion<RegionData> region in set)
                        {
                            RegionData value = region.Value;
                            if (value.GameObject == null) continue;
                            switch (value.RegionType)
                            {
                                case EnvironmentSoundManager.RegionType.Tree: trees.Add(value); break;
                                case EnvironmentSoundManager.RegionType.Pyrite: pyrites.Add(value); break;
                            }
                        }
                    }
                }
                finally { e.Dispose(); }
                if (trees.Count > m.MaxVisibleCount) keepBest(m, trees, m.MaxVisibleCount);
                if (pyrites.Count > m.MaxVisibleCount) keepBest(m, pyrites, m.MaxVisibleCount);

                // switched off: those no longer kept
                for (int i = 0; i < previous.Count; i++)
                {
                    RegionData r = previous[i];
                    if (r == null || Has(trees, r) || Has(pyrites, r)) continue;
                    GameObject go = r.GameObject;
                    if (go != null) go.SetActive(false);
                }
                // switched on: those that were not (same order as the game: trees then pyrite)
                for (int i = 0; i < trees.Count; i++)
                {
                    GameObject go = trees[i].GameObject;
                    if (!go.activeSelf) go.SetActive(true);
                }
                for (int i = 0; i < pyrites.Count; i++)
                {
                    GameObject go = pyrites[i].GameObject;
                    if (!go.activeSelf) go.SetActive(true);
                }
                m.VisibleRegionCount = trees.Count + pyrites.Count;
            }
            catch
            {
                // error halfway (the game would have had the same): like the game, the old zones are switched off
                force = true;
                for (int i = 0; i < previous.Count; i++)
                {
                    try { if (previous[i] != null && previous[i].GameObject != null) previous[i].GameObject.SetActive(false); } catch { }
                }
                throw;
            }
            finally { previous.Clear(); }
        }

        static bool Has(List<RegionData> list, RegionData r)
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], r)) return true;
            return false;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            lastManager = null;
            previous.Clear();
            force = true;
        }
    }
}
