using System;
using HarmonyLib;
using SeaPower;

namespace SeaPowerTogether.Time
{
    /// <summary>
    /// Experimental: hold the clock above the per-mission compression the game keeps
    /// re-applying.
    ///
    /// Measured on 0.8.6 with Intro/01: GameTime.SetTimeCompression(100) is accepted
    /// (the stored value really becomes 100) and then something writes 20 back within
    /// half a second, every time. The writers are the mission's authored
    /// Environment.TimeCompression (pushed through OnValidate) and the aircraft attack
    /// state machine (AircraftStates.EngageSurfaceContact/LevelAttack.onUpdate), both of
    /// which call the *property setter* GameTime.set_TimeCompression. Raising the ladder
    /// index does nothing because they write a literal value, not an index.
    ///
    /// So the only generic way to run faster is to intercept the setter. This is
    /// deliberately opt-in (Debug/ForceTimeCompression, 0 = off) because it overrides
    /// the mission author's pacing: anything below the target is lifted to it. Pause is
    /// preserved - a zero/negative request is left alone.
    ///
    /// Fidelity warning: GameTime._physicsTimeScaleCap is 10, so above 10x the physics
    /// already runs on its approximation path. Trained-at-100x behaviour should be
    /// validated at 1x before it is trusted.
    /// </summary>
    public static class CompressionFloor
    {
        /// <summary>Lift every positive speed request to at least this much (0 = disabled).</summary>
        public static float Target;

        /// <summary>Log a stack trace the next few times the game pauses or stops the clock.</summary>
        public static bool TracePauses;

        /// <summary>
        /// Keep the clock running for unattended runs.
        ///
        /// Measured source of the mid-run pause: the game pops a mission message modal
        /// (SeaPower.RichMissionMessages.CreateMissionPopupModal) and pauses so the
        /// player can read it - the call arrives from NoesisView.LateUpdate. A training
        /// loop that stalls there loses the rest of the episode, so this resumes the
        /// clock whenever something else paused it.
        /// </summary>
        public static bool AutoUnpause;

        private static int _pauseLogs;

        public static bool Active => Target > 0.05f;

        /// <summary>Called from the pause patches; limited so a repeated call does not flood the log.</summary>
        public static void LogPause(string what)
        {
            if (!TracePauses || _pauseLogs >= 3) return;
            _pauseLogs++;
            Plugin.Log.LogWarning("[Trace] " + what
                + "  tc=" + GameTime.TimeCompression.ToString("F2")
                + "  paused=" + GameTime.IsPaused()
                + "  call #" + _pauseLogs + "\n" + System.Environment.StackTrace);
        }

        public static void ResetTrace()
        {
            _pauseLogs = 0;
        }
    }

    [HarmonyPatch(typeof(GameTime), "set_TimeCompression")]
    internal static class Patch_GameTime_setTimeCompression_Floor
    {
        private static void Prefix(ref float value)
        {
            if (!CompressionFloor.Active) return;
            if (value <= 0.05f) return;              // pause stays pause
            if (value >= CompressionFloor.Target) return;
            value = CompressionFloor.Target;
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.StopTimeCompression))]
    internal static class Patch_StopTimeCompression_Trace
    {
        private static void Prefix() => CompressionFloor.LogPause("StopTimeCompression");
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.Pause))]
    internal static class Patch_Pause_Trace
    {
        private static void Prefix(bool muteSounds) => CompressionFloor.LogPause("Pause(" + muteSounds + ")");
    }
}
