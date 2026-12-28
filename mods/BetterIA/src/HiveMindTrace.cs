// Castle Story Fix - Better IA : readable position of an object, for log messages.
using UnityEngine;

namespace CastleStoryFix
{
    public static class HiveMindTrace
    {
        internal static string Pos(Component c)
        {
            if (c == null) return "?";
            Vector3 p = c.transform.position;
            return string.Format("({0:0}, {1:0}, {2:0})", p.x, p.y, p.z);
        }
    }
}
