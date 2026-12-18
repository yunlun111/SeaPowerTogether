using HarmonyLib;
using SeaPower;

namespace SeaPowerTogether.Time
{
    /// <summary>
    /// On a guest, the game's own clock buttons and the spacebar must not move
    /// the local clock: they become a request upstream. The host answers with a
    /// TimeState and the guest's clock follows that. Only live sessions are
    /// intercepted - the load path calls Pause() itself and must not be caught.
    /// </summary>
    internal static class TimeIntercept
    {
        public static bool Active =>
            Plugin.Instance != null &&
            !Plugin.Instance.Net.IsHost &&
            Plugin.Instance.Net.IsConnectedToHost &&
            Plugin.Instance.Session != null &&
            Plugin.Instance.Session.IsLive &&
            !Plugin.Instance.Time.IsApplyingAuthoritative;
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.SetTimeCompression))]
    internal static class Patch_Time_SetTimeCompression
    {
        private static bool Prefix(float __0)
        {
            if (!TimeIntercept.Active) return true;
            Plugin.Instance.Time.LocalRequest(NearestTier(__0), false);
            return false;
        }

        internal static int NearestTier(float value)
        {
            var v = TimeAuthority.TierValues;
            int best = 1;
            float bestDelta = float.MaxValue;
            for (int i = 1; i < v.Length; i++)
            {
                float d = System.Math.Abs(v[i] - value);
                if (d < bestDelta) { bestDelta = d; best = i; }
            }
            return best;
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.IncreaseTimeCompression))]
    internal static class Patch_Time_Increase
    {
        private static bool Prefix()
        {
            if (!TimeIntercept.Active) return true;
            Plugin.Instance.Time.LocalSpeedUp();
            return false;
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.DecreaseTimeCompression))]
    internal static class Patch_Time_Decrease
    {
        private static bool Prefix()
        {
            if (!TimeIntercept.Active) return true;
            Plugin.Instance.Time.LocalSpeedDown();
            return false;
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.Pause))]
    internal static class Patch_Time_Pause
    {
        private static bool Prefix()
        {
            if (!TimeIntercept.Active) return true;
            var t = Plugin.Instance.Time;
            t.LocalRequest(t.LocalTier, true);
            return false;
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.StopTimeCompression))]
    internal static class Patch_Time_Stop
    {
        private static bool Prefix()
        {
            if (!TimeIntercept.Active) return true;
            var t = Plugin.Instance.Time;
            t.LocalRequest(t.LocalTier, false);
            return false;
        }
    }
}
