// Castle Story Fix - Better IA: main camera looked up once per frame (Performance)
//
// Camera.main is not cached by Unity 5.6: every call searches the engine again for the "MainCamera" camera.
// The labels above units, the "behind the camera" detectors, the panels facing the camera, the distance-based
// sizes, the beacons and the UI elements that follow an object each call it every frame: about 400 lookups per
// frame in a game.
// Here: in these functions only (list below), the call to Camera.main is replaced by Main(), which keeps the
// camera found until the next frame. If it was destroyed in between (scene change, back to the menu),
// or if there was none, the lookup is done again. The game never changes its main camera during a game
// (no code retags or enables another "MainCamera" camera): the result is the same camera.
// Setting off: Main() returns Camera.main on every call, like the game.
// Local display: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CastleStoryFix
{
    public class PerfCameraModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static bool on;
        static Camera cached;
        static int cachedEpoch = -1;
        static int epoch;
        Harmony harmony;

        // game functions where Camera.main is replaced: type, name, number of calls expected in the game IL
        static readonly string[][] targets =
        {
            new[] { "Brix.NewUI.OverheadDisplay.OverheadDisplay", "CheckCloseEnough", "1" },
            new[] { "Brix.NewUI.OverheadDisplay.OverheadDisplay", "BrixUpdate", "1" },
            new[] { "BehindCameraDetector", "ComputeBehindCamera", "1" },
            new[] { "Brix.Legacy.Facing", "Face", "2" },
            new[] { "Brix.Legacy.DistanceScale", "distanceScale", "1" },
            new[] { "Brix.Legacy.Beacon", "CheckCloseEnough", "1" },
            new[] { "Brix.UI.Builder.Widget.LayoutElementWidgetComponent", "OnPosTrack", "1" },
            new[] { "Brix.UI.Builder.Widget.LayoutElementWidgetComponent", "IsBehindCamera", "1" },
        };

        static string failure;
        static int replaced;

        static int Expected(MethodBase m)
        {
            if (m == null) return -1;
            foreach (string[] c in targets)
                if (m.DeclaringType != null && m.DeclaringType.FullName == c[0] && m.Name == c[1]) return int.Parse(c[2]);
            return -1;
        }

        void Awake()
        {
            active = ModSettings.Perf;
            on = active.Value;
            active.SettingChanged += (s, e) => { on = active.Value; cached = null; cachedEpoch = -1; };
            SceneManager.sceneLoaded += OnScene;
            harmony = new Harmony("castlestoryfix.betteria.perf.camera");
            Assembly game = typeof(Brix.NewUI.OverheadDisplay.OverheadDisplay).Assembly;
            int ok = 0;
            foreach (string[] c in targets)
            {
                MethodInfo m = null;
                try
                {
                    Type t = game.GetType(c[0], false);
                    if (t == null) throw new Exception(c[0] + " not found");
                    m = Fields.Need(t, c[1]);
                    failure = null;
                    harmony.Patch(m, transpiler: new HarmonyMethod(typeof(PerfCameraModule), "MainTranspiler"));
                    if (failure != null) throw new Exception(failure);
                    ok++;
                }
                catch (Exception e)
                {
                    // transpiler removed: the function stays the game's (and does not bother other mods that change it)
                    try { if (m != null) harmony.Unpatch(m, HarmonyPatchType.Transpiler, harmony.Id); } catch { }
                    BetterIAPlugin.Log.LogWarning("Main camera looked up once per frame: " + c[1] + " not hooked, game behaviour (" + e.GetBaseException().Message + ")");
                }
            }
            if (ok > 0) BetterIAPlugin.Log.LogInfo("Main camera looked up once per frame: " + ok + "/" + targets.Length + " functions, " + replaced + " calls replaced");
        }

        void Update() { epoch++; }

        static void OnScene(Scene s, LoadSceneMode m) { cached = null; cachedEpoch = -1; }

        // Same camera as Camera.main, kept until the next frame.
        public static Camera Main()
        {
            if (!on) return Camera.main;
            if (cachedEpoch == epoch && cached != null) return cached;
            Camera c = Camera.main;
            cached = c;
            cachedEpoch = c != null ? epoch : -1;
            return c;
        }

        // Replaces each "call Camera::get_main()" with "call PerfCameraModule::Main()" (same stack: nothing -> Camera).
        // If the number of calls found is not the expected one, nothing is changed (and the transpiler is removed).
        static IEnumerable<CodeInstruction> MainTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int expected = Expected(original);
            MethodInfo getMain = AccessTools.PropertyGetter(typeof(Camera), "main");
            MethodInfo main = AccessTools.Method(typeof(PerfCameraModule), "Main");
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) && Equals(list[i].operand, getMain))
                    n++;
            if (n != expected || n <= 0)
            {
                failure = n + " Camera.main call(s) found, " + expected + " expected";
                return list;
            }
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) && Equals(list[i].operand, getMain))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = main;
                }
            replaced += n;
            return list;
        }

        void OnDestroy()
        {
            on = false;
            cached = null;
            SceneManager.sceneLoaded -= OnScene;
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
