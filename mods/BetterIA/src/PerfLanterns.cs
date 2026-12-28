// Castle Story Fix - Better IA: lanterns and torches that only rewrite what changes (Performance)
//
// Every frame, for each object concerned:
//  - LanterneScript.Update: lantern colour from the time of day (gradient), then rewrites the intensity, range and
//    colour of its light and the "_Gain" of its material, even when the colour has not changed (full night or day);
//  - Torche.Update and LanternSoundController.Update: send the "Torch_Intensity" parameter to the audio engine (Wwise)
//    with the intensity of their light, even when it has not changed.
// Here: the same computation, but the write is only done if the value differs from the last one written. It is done
// anyway:
//  - if the object was not updated in the previous frame (object turned off then on, taken from the pool...);
//  - at least every 0.25 s (if someone else had changed the light or if the audio engine had lost the
//    value, it is set again as the game does);
//  - for the lantern: if its light was off (turned on like the game), or if its material was replaced;
//  - for the sound: as long as the audio engine is not ready (the game then writes its warning, as before).
// The values written are the game's, at the same moment: identical light and sound.
// Local: nothing changes in the game or on the network.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Brix.Audio;
using Brix.Game.Components;
using Brix.Legacy;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfLanternsModule : MonoBehaviour
    {
        const float Reminder = 0.25f;

        sealed class State
        {
            internal int frame;          // last frame updated
            internal float reminder;     // next forced write (Time.unscaledTime)
            internal Color color;        // lantern: last colour written
            internal Material material;  // lantern: material that received _Gain
            internal float value;        // sound: last intensity sent
            internal bool written;
        }

        static ConfigEntry<bool> active;
        static Func<LanterneScript, Light> lightOf;
        static Func<LanterneScript, Renderer> rendererOf;
        static readonly Dictionary<MonoBehaviour, State> states = new Dictionary<MonoBehaviour, State>(SameRef<MonoBehaviour>.Instance);
        static readonly List<MonoBehaviour> dead = new List<MonoBehaviour>();
        static int errors;
        float nextCleanup;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            active.SettingChanged += (s, e) => states.Clear();
            harmony = new Harmony("castlestoryfix.betteria.perf.lanternes");
            try
            {
                lightOf = Fields.Getter<LanterneScript, Light>("_light");
                rendererOf = Fields.Getter<LanterneScript, Renderer>("_renderer");
                harmony.Patch(Fields.Need(typeof(LanterneScript), "Update", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLanternsModule), "LanternPrefix"));
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Lighter lanterns and torches: lanterns not hooked, game behaviour (" + e.Message + ")");
            }
            try
            {
                harmony.Patch(Fields.Need(typeof(Torche), "Update", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLanternsModule), "TorchPrefix"));
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Lighter lanterns and torches: torches not hooked, game behaviour (" + e.Message + ")");
            }
            try
            {
                harmony.Patch(Fields.Need(typeof(LanternSoundController), "Update", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfLanternsModule), "LanternSoundPrefix"));
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogWarning("Lighter lanterns and torches: lantern sound not hooked, game behaviour (" + e.Message + ")");
            }
        }

        static State StateOf(MonoBehaviour m, int frame, float now, out bool force)
        {
            State e;
            if (!states.TryGetValue(m, out e)) { e = new State(); states[m] = e; }
            force = !e.written || e.frame != frame - 1 || now >= e.reminder;
            e.frame = frame;
            return e;
        }

        // LanterneScript.Update replayed.
        static bool LanternPrefix(LanterneScript __instance)
        {
            if (active == null || !active.Value) return true;
            try
            {
                Light light = lightOf(__instance);
                Renderer renderer = rendererOf(__instance);
                float hour = Journee.instance.Heure;
                Color color = __instance.LanterneGradient.Evaluate(hour / 24f);
                bool force;
                float now = Time.unscaledTime;
                State e = StateOf(__instance, Time.frameCount, now, out force);
                if (color.a > 0f)
                {
                    if (!light.enabled) { light.enabled = true; force = true; }
                    Material mat = renderer != null ? renderer.sharedMaterial : null;
                    if (renderer != null && !ReferenceEquals(mat, e.material)) force = true;
                    if (force || !Same(color, e.color))
                    {
                        light.intensity = color.a * __instance.intensity;
                        light.range = color.a * __instance.range;
                        light.color = color;
                        if (renderer != null)
                        {
                            Material m = renderer.material;
                            m.SetFloat("_Gain", color.a);
                            e.material = m;
                        }
                        e.color = color;
                        e.written = true;
                        e.reminder = now + Reminder;
                    }
                }
                else
                {
                    if (light.enabled) light.enabled = false;
                    e.written = false; // next night: everything is rewritten
                }
                return false;
            }
            catch (Exception ex)
            {
                if (errors++ < 3) BetterIAPlugin.Log.LogWarning("Lighter lanterns and torches: " + ex.Message + ", game computation used");
                return true;
            }
        }

        // exact comparison (Unity's Color equality is approximate)
        static bool Same(Color a, Color b) { return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a; }

        static bool TorchPrefix(Torche __instance) { return Sound(__instance, __instance.pointLight); }

        static bool LanternSoundPrefix(LanternSoundController __instance) { return Sound(__instance, __instance.pointLight); }

        // Torche.Update / LanternSoundController.Update replayed.
        static bool Sound(MonoBehaviour b, Light pointLight)
        {
            if (active == null || !active.Value) return true;
            if (pointLight == null) return false; // the game does nothing
            float v = pointLight.intensity;
            bool force;
            float now = Time.unscaledTime;
            State e = StateOf(b, Time.frameCount, now, out force);
            if (!force && v == e.value) return false;
            bool ready = SoundEngine.EngineIsReady;
            SoundEngine.SetParam("Torch_Intensity", v, b.gameObject);
            e.value = v;
            e.written = ready;   // engine not ready: nothing was sent, retried next frame
            e.reminder = now + Reminder;
            return false;
        }

        void Update()
        {
            float now = Time.unscaledTime;
            if (now < nextCleanup) return;
            nextCleanup = now + 60f;
            dead.Clear();
            foreach (var kv in states) if (kv.Key == null) dead.Add(kv.Key);
            foreach (var m in dead) states.Remove(m);
            dead.Clear();
        }

        void OnDestroy()
        {
            states.Clear();
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
