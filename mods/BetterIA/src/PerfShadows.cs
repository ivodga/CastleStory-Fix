// Castle Story Fix - Better IA : adjustable shadow distance and cascades (Performance, local display)
//
// The game sets shadows from its quality profile (QualitySettings): 400 m and 4 cascades in "Standard", with no
// setting in its options. Shadows count in CPU-side rendering: lowering them saves frame time, at the cost of missing
// shadows far away (distance) or blurrier ones up close (cascades).
// Settings at the game values (400, 4): nothing is forced, the game keeps control. Otherwise the chosen value is
// applied, and applied again if the game changes quality profile (it then restores the profile's). Going back to the
// game value restores the current profile's.
// Local display: nothing changes in the game or on the network.
using System;
using BepInEx.Configuration;
using UnityEngine;

namespace CastleStoryFix
{
    public class PerfShadowsModule : MonoBehaviour
    {
        const int GameDistance = 400, GameCascades = 4;
        static ConfigEntry<int> distance, cascades;
        int level = -1;
        float profileDistance;
        int profileCascades;
        float nextCheck;
        bool failed, overridden;

        void Awake()
        {
            distance = BetterIAPlugin.Cfg.Bind(ModSettings.Performance, "Shadow distance", GameDistance,
                new ConfigDescription("No shadows beyond. Shorter = faster.",
                    new AcceptableValueRange<int>(50, 1000), 122, "format:{0} m"));
            cascades = BetterIAPlugin.Cfg.Bind(ModSettings.Performance, "Shadow cascades", GameCascades,
                new ConfigDescription("Fewer = faster, near shadows less sharp.",
                    new AcceptableValueList<int>(1, 2, 4), 123));
            distance.SettingChanged += (s, e) => nextCheck = 0f;
            cascades.SettingChanged += (s, e) => nextCheck = 0f;
        }

        void Update()
        {
            if (failed || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.5f;
            try
            {
                int q = QualitySettings.GetQualityLevel();
                if (q != level)
                {
                    // new profile (or first pass): its values are the game's
                    level = q;
                    profileDistance = QualitySettings.shadowDistance;
                    profileCascades = QualitySettings.shadowCascades;
                }
                bool want = distance.Value != GameDistance || cascades.Value != GameCascades;
                if (!want && !overridden) return; // game values: nothing touched
                overridden = want;
                float d = distance.Value == GameDistance ? profileDistance : distance.Value;
                int c = cascades.Value == GameCascades ? profileCascades : cascades.Value;
                if (QualitySettings.shadowDistance != d) QualitySettings.shadowDistance = d;
                if (QualitySettings.shadowCascades != c) QualitySettings.shadowCascades = c;
            }
            catch (Exception e)
            {
                failed = true;
                BetterIAPlugin.Log.LogWarning("Shadows: setting impossible, game behaviour (" + e.Message + ")");
            }
        }
    }
}
