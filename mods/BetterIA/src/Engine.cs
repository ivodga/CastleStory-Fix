// Castle Story Fix - Engine (BepInEx 5, .NET 3.5)
//
// Replaces the old v0.5 patch of the globalgamemanagers file, now set live:
// Unity's "Maximum Allowed Timestep" (Time.maximumDeltaTime). When a frame is slow, Unity replays the whole AI
// (FixedUpdate, 50 times per second) to catch up, at most "max timestep / 0.02 s" times per frame. The original
// game allows 0.333 s (up to 16 catch-ups, snowball effect); 0.1 s = 5 catch-ups at most.
using System;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace CastleStoryFix
{
    public class EngineModule : MonoBehaviour
    {
        const float GameDefault = 1f / 3f; // original game value
        // fixed values (old settings « Limiter le rattrapage » and « Rattrapage max »)
        const bool limitCatchUp = true;
        const float maxTimestep = 0.1f;

        void Awake()
        {
            CfgRename.Drop(BetterIAPlugin.Cfg, "Moteur", "Limiter le rattrapage", "Rattrapage max",
                "Limiter le rattrapage après un ralentissement", "Limiter le rattrapage de l’IA", "Rattrapage maximum par image", "Pas de temps maximum");
            Apply();
        }

        void Apply()
        {
            try
            {
                float v = limitCatchUp ? Mathf.Clamp(maxTimestep, 0.04f, 0.34f) : GameDefault;
                Time.maximumDeltaTime = v;
                BetterIAPlugin.Log.LogInfo("Maximum timestep: " + v.ToString("0.000") + " s (at most " + Mathf.FloorToInt(v / Time.fixedDeltaTime + 0.001f) + " AI ticks caught up per frame)");
            }
            catch (Exception e)
            {
                BetterIAPlugin.Log.LogError("Engine: could not set the timestep\n" + e);
            }
        }
    }
}
