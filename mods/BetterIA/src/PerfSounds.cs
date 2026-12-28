// Castle Story Fix - Better IA : lighter sound source positions (Performance, local)
//
// Each sound source (AkGameObj, Wwise audio engine) does every frame, in its Update:
//  - the object's position for environment zones (reverb), read even when nothing needs redoing (UpdateAuxSend does
//    nothing as long as its zone has not changed: isDirty false);
//  - its position, then transform.forward and transform.up read up to three times each (compare, copy, send).
// Here: the same Update, but the position for the environment is only read when the environment needs redoing, and
// forward / up are read once. The values compared, kept and sent to the audio engine are the same (nothing moves
// during the call), in the same order: the sound is identical.
// Local: nothing changes in the game or on the network.
using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfSoundsModule : MonoBehaviour
    {
        static ConfigEntry<bool> active;
        static Func<AkGameObj, bool> staticOf;
        static Func<AkGameObj, AkGameObjPositionData> posOf;
        static Func<AkGameObj, AkGameObjEnvironmentData> envOf;
        static Func<AkGameObjEnvironmentData, bool> dirtyOf;
        Harmony harmony;

        void Awake()
        {
            active = ModSettings.Perf;
            harmony = new Harmony("castlestoryfix.betteria.perf.sons");
            try
            {
                staticOf = Fields.Getter<AkGameObj, bool>("isStaticObject");
                posOf = Fields.Getter<AkGameObj, AkGameObjPositionData>("m_posData");
                envOf = Fields.Getter<AkGameObj, AkGameObjEnvironmentData>("m_envData");
                dirtyOf = Fields.Getter<AkGameObjEnvironmentData, bool>("isDirty");
                harmony.Patch(Fields.Need(typeof(AkGameObj), "Update", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(PerfSoundsModule), "UpdatePrefix"));
            }
            catch (Exception e)
            {
                try { harmony.UnpatchSelf(); } catch { }
                BetterIAPlugin.Log.LogWarning("Lighter sound positions: not hooked, game behaviour (" + e.Message + ")");
            }
        }

        // AkGameObj.Update replayed.
        static bool UpdatePrefix(AkGameObj __instance)
        {
            if (!active.Value) return true;
            AkGameObjEnvironmentData env = envOf(__instance);
            if (__instance.isEnvironmentAware && env != null && dirtyOf(env))
                env.UpdateAuxSend(__instance.gameObject, __instance.transform.position);
            if (!staticOf(__instance))
            {
                Vector3 position = __instance.GetPosition();
                Transform t = __instance.transform;
                Vector3 forward = t.forward, up = t.up;
                AkGameObjPositionData pd = posOf(__instance);
                if (!(pd.position == position) || !(pd.forward == forward) || !(pd.up == up))
                {
                    pd.position = position;
                    pd.forward = forward;
                    pd.up = up;
                    AkSoundEngine.SetObjectPosition(__instance.gameObject, position.x, position.y, position.z,
                        forward.x, forward.y, forward.z, up.x, up.y, up.z);
                }
            }
            return false;
        }

        void OnDestroy()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
        }
    }
}
