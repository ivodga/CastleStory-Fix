// Castle Story Fix - Better IA (BepInEx 5 + Harmony, .NET 3.5)
//
// One mod for all the fixes to how units behave:
//  - Archers  (Archers.cs)  : arrow release, holding position, aiming while standing;
//  - Hive mind (HiveMind.cs) : worker dispatch;
// (diagnostic tools live in the Debug Tools mod)
//  - Engine   (Engine.cs)   : cap on AI catch-up when a frame is slow;
//  - Fast loading (GcPause.cs) : no memory cleanup while a world loads;
//    + memory around saves: cleanup before/after writing, safety net at 600 MB, last cleanup before running out of
//      memory (GC_max_retries) (GcPause.cs);
//  - Extra unloads (Unloading.cs) : two redundant Resources.UnloadUnusedAssets calls of the game removed;
//  - Alarm    (Alarm.cs)    : on the call to arms, workers drop their load right away (spread over a few frames);
//  - Tasks    (TaskCrew.cs) : − / + Bricktron count of a task, adjustable cap, large zones
//    (and RepairStructures.cs : the Repair task also repairs damaged structures, not only blocks)
//    (former Task Crew Plus mod);
//  - Dust (Dust.cs) : at most N stone dust clouds per frame when blocks are damaged;
//  - Lua (LuaCleanup.cs) : the Lua engine lists no longer keep track of dead tables and functions;
//  - Lua (LuaCache.cs) : a given Lua file is compiled once per Lua engine;
//  - Menus (FastMenus.cs) : menu items are no longer created 2 or 3 times when it opens;
//  - Chain explosions (ChainExplosions.cs) : one barrel explosion per frame, the next ones right after.
//  - Rubble (Rubble.cs) : explosions no longer leave rubble (dust kept);
//  - Performance (one switch, Perf*.cs ; field access: Fields.cs) :
//    build-site menu refreshed once per frame (PerfBuildSites.cs), animation tracking read once per layer and the
//    Bricktron duplicate (PerfAnimations.cs), useless visibility computation removed (PerfVisibility.cs), terrain hits
//    without redraw (PerfTerrain.cs), damaged blocks redrawn when their look changes (PerfDamagedBlocks.cs), compasses
//    without useless creation (PerfCompasses.cs), ambient sounds recomputed when the camera moves
//    (PerfAmbientSounds.cs), block drawing objects destroyed (PerfBlockShapes.cs), lighter unit labels
//    (PerfLabels.cs), far clouds turned by a single script (PerfClouds.cs), lighter shooter targeting: enemies
//    tested from nearest to farthest, same target as the game (PerfTargeting.cs), lighter faction vision: allied unit
//    positions read once per step of the "who sees whom" computation (PerfSharedVision.cs), Lua value reserve cut
//    from 10.5 million slots (~300 MB walked at each memory cleanup) to 1 million, grown when needed
//    (PerfLuaReserve.cs), workbench menus refreshed once per selection: each panel redrawn once per Lua cascade
//    (PerfPanels.cs), two navigation debug strings nothing reads, no longer built at each move (PerfNavigation.cs),
//    blueprint and block outlines: the replaced mesh is destroyed (PerfOutlines.cs), tool list returned to the pool
//    during placement (PerfToolList.cs), Harmony memory freed: Cecil bodies kept for nothing by HarmonyX after each
//    patch, ~100 MB walked at each cleanup (PerfHarmony.cs), Lua call stacks of 2 MB instead of 15 (PerfLuaStacks.cs),
//    animators without controller turned off (PerfAnimators.cs), first save prepared in advance (PerfSave.cs),
//    animator of hidden labels turned off (PerfLabelAnimators.cs), UI elements that follow an object realigned once
//    less per frame (PerfRealign.cs), main camera looked up once per frame (PerfCamera.cs), bursts of warnings of the
//    game log cut (PerfGameLog.cs), vegetation detail at a fixed rate (PerfGardener.cs), lighter fireflies
//    (PerfFireflies.cs), unit names no longer read for the disabled log (PerfTaskLog.cs), lanterns and torches that only
//    write what changes (PerfLanterns.cs), sentinel pylon gem off screen (PerfWorldAnimators.cs, off by default), task
//    beacon text (PerfBeacons.cs), task buttons refreshed once per tool change (PerfPanels.cs), menu descriptions freed
//    after building (PerfLuaDescriptions.cs).
// Each part keeps its own code; settings merged in 1.38.0 (ModSettings.cs): Optimizations (one switch for all the
// performance parts), HiveMind, Alarm, Shoot without moving, shadows and tasks. Dust (8 per frame) and structure
// repair: fixed.
// 1.40.0: code in English; displayed labels follow the game language (lang/fr.json, Mod Manager ModLang).
// 1.40.1: info above units, the "released" handler of the overhead key is guarded too (exceptions after leaving a game).
// 1.40.2: garbage collector tweaks (spaced collections, finalizer collections removed) under their own setting, off by
// default (suspected of the mono.dll crashes in the finalizer thread); destroyed label drivers unsubscribed at each
// scene change (they kept the previous game in memory).
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace CastleStoryFix
{
    [BepInPlugin("castlestoryfix.betteria", "Castle Story Fix - Better IA", "1.41.2")]
    public class BetterIAPlugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigFile Cfg;

        readonly List<MonoBehaviour> modules = new List<MonoBehaviour>();

        void Awake()
        {
            Log = Logger;
            Cfg = Config;

            // Each part declares its settings and sets its hooks in its own Awake, as before.
            modules.Add(gameObject.AddComponent<ArchersModule>());
            modules.Add(gameObject.AddComponent<HiveMindModule>());
            modules.Add(gameObject.AddComponent<EngineModule>());
            modules.Add(gameObject.AddComponent<AlarmModule>());
            modules.Add(gameObject.AddComponent<GcPauseModule>());
            modules.Add(gameObject.AddComponent<UnloadingModule>());
            modules.Add(gameObject.AddComponent<FastMenusModule>());
            modules.Add(gameObject.AddComponent<LuaCacheModule>());
            modules.Add(gameObject.AddComponent<LuaCleanupModule>());
            modules.Add(gameObject.AddComponent<GameFixesModule>());
            modules.Add(gameObject.AddComponent<TaskCrewModule>());
            modules.Add(gameObject.AddComponent<ChainExplosionsModule>());
            modules.Add(gameObject.AddComponent<RubbleModule>());
            modules.Add(gameObject.AddComponent<DustModule>());
            // Performance: each part hooks itself (try/catch) and keeps the game behaviour if it fails
            modules.Add(gameObject.AddComponent<PerfBuildSitesModule>());
            modules.Add(gameObject.AddComponent<PerfAnimationsModule>());
            modules.Add(gameObject.AddComponent<PerfVisibilityModule>());
            modules.Add(gameObject.AddComponent<PerfTerrainModule>());
            modules.Add(gameObject.AddComponent<PerfDamagedBlocksModule>());
            modules.Add(gameObject.AddComponent<PerfCompassesModule>());
            modules.Add(gameObject.AddComponent<PerfAmbientSoundsModule>());
            modules.Add(gameObject.AddComponent<PerfBlockShapesModule>());
            modules.Add(gameObject.AddComponent<PerfLabelsModule>());
            modules.Add(gameObject.AddComponent<PerfLayoutModule>()); // LayoutElementWidgetComponent asleep without clipping or locking (PerfLayout.cs)
            modules.Add(gameObject.AddComponent<PerfCloudsModule>());
            modules.Add(gameObject.AddComponent<PerfTargetingModule>());
            modules.Add(gameObject.AddComponent<PerfSharedVisionModule>());
            modules.Add(gameObject.AddComponent<PerfLuaReserveModule>());
            modules.Add(gameObject.AddComponent<PerfLuaTablesModule>()); // Lua tables without finalizer (PerfLuaTables.cs)
            modules.Add(gameObject.AddComponent<PerfShadowsModule>()); // adjustable shadow distance and cascades (PerfShadows.cs)
            modules.Add(gameObject.AddComponent<PerfSoundsModule>()); // sound source position read once (PerfSounds.cs)
            modules.Add(gameObject.AddComponent<HiveMindTasksModule>()); // dispatch of quarries, levelling, tunnels, harvests, repairs, cleanup (HiveMindTasks.cs)
            modules.Add(gameObject.AddComponent<PerfPanelsModule>());
            modules.Add(gameObject.AddComponent<PerfNavigationModule>()); // navigation debug strings (PerfNavigation.cs)
            modules.Add(gameObject.AddComponent<PerfOutlinesModule>()); // replaced outline mesh destroyed (PerfOutlines.cs)
            modules.Add(gameObject.AddComponent<PerfToolListModule>()); // tool list returned to the pool during placement (PerfToolList.cs)
            modules.Add(gameObject.AddComponent<PerfHarmonyModule>()); // Cecil bodies kept by HarmonyX freed (PerfHarmony.cs)
            modules.Add(gameObject.AddComponent<PerfLuaStacksModule>()); // Lua call stacks of 2 MB instead of 15 (PerfLuaStacks.cs)
            modules.Add(gameObject.AddComponent<PerfAnimatorsModule>()); // animators without controller turned off (PerfAnimators.cs)
            modules.Add(gameObject.AddComponent<RepairStructuresModule>()); // the Repair task also repairs structures (RepairStructures.cs)
            modules.Add(gameObject.AddComponent<PerfSaveModule>()); // JSON contracts of the save prepared in advance (PerfSave.cs)
            modules.Add(gameObject.AddComponent<PerfCraftersModule>()); // workshop AI trees built once (PerfCrafters.cs)
            modules.Add(gameObject.AddComponent<PerfCameraModule>()); // Camera.main looked up once per frame (PerfCamera.cs)
            modules.Add(gameObject.AddComponent<PerfLabelAnimatorsModule>()); // animator of hidden labels turned off (PerfLabelAnimators.cs)
            modules.Add(gameObject.AddComponent<PerfRealignModule>()); // TrimAndClamp: Update-phase passes skipped (PerfRealign.cs)
            modules.Add(gameObject.AddComponent<PerfGameLogModule>()); // Brix.Engine.MegaVoxel log on ERROR (PerfGameLog.cs)
            modules.Add(gameObject.AddComponent<PerfGardenerModule>()); // Gardener at 6,000 chunks per second (PerfGardener.cs)
            modules.Add(gameObject.AddComponent<PerfFirefliesModule>()); // firefly lists and searches shared within the frame (PerfFireflies.cs)
            modules.Add(gameObject.AddComponent<PerfTaskLogModule>()); // names read for disabled Info lines (PerfTaskLog.cs)
            modules.Add(gameObject.AddComponent<PerfLanternsModule>()); // lanterns and torches: write only what changes (PerfLanterns.cs)
            modules.Add(gameObject.AddComponent<PerfWorldAnimatorsModule>()); // Sentinel Ward in CullUpdateTransforms (PerfWorldAnimators.cs)
            modules.Add(gameObject.AddComponent<PerfBeaconsModule>()); // task beacon text kept (PerfBeacons.cs)
            modules.Add(gameObject.AddComponent<PerfLabelCanvasesModule>()); // hidden, non-clickable label elements removed from drawing (PerfLabelCanvases.cs)
            modules.Add(gameObject.AddComponent<PerfCanvasTrackingModule>()); // label position written only when it changes (PerfCanvasTracking.cs)
            modules.Add(gameObject.AddComponent<PerfLuaDescriptionsModule>()); // Lua tables describing UI values freed after building (PerfLuaDescriptions.cs)
            modules.Add(gameObject.AddComponent<PerfFactoryModule>()); // folder of created objects checked once (PerfFactory.cs)

            // renamed settings: old values carried over (after every Bind)
            CfgMigration.Run(Config);
            // 1.38.0: merged settings (Optimizations, HiveMind, Alarm, Shoot without moving) or fixed ones: old lines removed
            ModSettings.Cleanup(Config);
            // old options removed: erased from the file
            CfgRename.Drop(Config, "Moteur", "Mémoire max du chargement");
            CfgRename.Drop(Config, "Chargement", "Listes Lua débarrassées des objets disparus"); // renamed « Mémoire Lua allégée » (1.11.1)
            CfgRename.Drop(Config, "Chronomètre", "Chronomètre des à-coups", "Une ligne au plus toutes les");
            Log.LogInfo("Better IA ready: archers, worker hive mind, engine, alarm, tasks (" + TaskCrewModule.CrewCap + " Bricktron(s) max per task)");
            Refresh();
        }

        // "Refresh" button of the MODS menu (outside a game) and end of Awake. Modules already read "Optimizations"
        // when used or react to its change; only those that patch at launch only are handled here (Lua stacks,
        // Lua reserve). Nothing during a game.
        public void Refresh()
        {
            foreach (MonoBehaviour m in modules)
            {
                try
                {
                    var p = m as PerfLuaStacksModule; if (p != null) p.Refresh();
                    var r = m as PerfLuaReserveModule; if (r != null) r.Refresh();
                }
                catch (Exception e) { Log.LogWarning("Better IA: a module could not be refreshed (" + e.Message + ")"); }
            }
        }

        // Reloaded from the Mods menu: the parts stop with the mod.
        void OnDestroy()
        {
            foreach (MonoBehaviour m in modules)
                if (m != null) DestroyImmediate(m);
            modules.Clear();
            ModSettings.Forget();
        }

    }

}
