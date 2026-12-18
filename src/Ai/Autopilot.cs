using System.Collections.Generic;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Autopilot / 副官托管.
    ///
    /// When the player hands over, the adjutant becomes the officer of the watch:
    /// it re-runs its own evaluation every 15 seconds and executes any suggestion
    /// that carries an action, then reports what it did. The player can take the
    /// conn back at any moment - state is a single flag and nothing is scheduled
    /// beyond the next tick.
    ///
    /// It deliberately does NOT stack with auto-delegate: both would task the same
    /// idle hulls and the two orders would overwrite each other every few seconds
    /// (which is exactly what the log showed before this existed).
    /// </summary>
    public static class Autopilot
    {
        public static bool Enabled { get; private set; }
        public static string LastReport = "";
        public static int ActionsTotal;



        public static void Set(bool on)
        {
            Enabled = on;

            ActionsTotal = 0;
            LastReport = on ? "托管已开启，副官接管指挥" : "托管已取消，指挥权交还";
            Plugin.Log.LogInfo("[Auto] " + LastReport);
            try { Plugin.Instance.Hud.Log("[托管] " + LastReport); } catch { }
        }

        public static void Toggle() => Set(!Enabled);

        /// <summary>Surface a manual action in the same feed the autopilot uses.</summary>
        public static void ReportManual(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            LastReport = text;
            try { Plugin.Instance.Hud.Log("[手动] " + text); } catch { }
        }

        public static void Tick()
        {
            if (!Enabled) { BattlePlan.Reset(); return; }
            // guests forward orders; only the machine that runs the sim may autopilot
            if (Plugin.Instance != null && Plugin.Instance.Net.IsRunning && !Plugin.Instance.Net.IsHost) return;

            // The phase machine owns all tasking while the autopilot has the conn.
            // It decides when to change phase, applies the orders once, and only
            // re-issues them every RefreshSeconds. Advice is shown to the player but
            // never executed in the same tick, so two ideas can no longer alternate.
            BattlePlan.Tick();
            LastReport = "阶段 " + BattlePlan.Label;
        }
    }
}