using System.Text;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// What a unit can actually do, and which of its systems a mission needs on.
    ///
    /// A hull carries a fixed set: air/surface search radars, passive and active
    /// sonar, towed arrays, ESM, ECM, fire-control radars, a flight deck. Missions
    /// differ in which of those they must switch on - an ASW sweep is blind without
    /// active sonar, a shadowing task is better served by ESM than by radar - so the
    /// mapping lives here instead of being scattered through the task code.
    ///
    /// Panel shorthand: R radar, S passive sonar, A active sonar, T towed array,
    /// E ESM, C ECM, D flight deck.
    /// </summary>
    public static class UnitCapability
    {
        public static bool HasRadar(ObjectBase u)
        {
            var o = u?._obp;
            return o != null && (o._airSearchRadars.Count > 0 || o._surfaceSearchRadars.Count > 0);
        }

        public static bool HasSonar(ObjectBase u) => u?._obp != null && u._obp._sonarSystems.Count > 0;
        public static bool HasActiveSonar(ObjectBase u) => u?._obp != null && u._obp._activeSonarSystems.Count > 0;
        public static bool HasTowedSonar(ObjectBase u) => u?._obp != null && u._obp._towedSonarSystems.Count > 0;
        public static bool HasEsm(ObjectBase u) => u?._obp != null && u._obp._esmSystems.Count > 0;
        public static bool HasEcm(ObjectBase u) => u?._obp != null && u._obp._ecmSystems.Count > 0;
        public static bool HasFlightDeck(ObjectBase u) => u?._obp != null && u._obp._flightDeck != null;
        public static bool HasWeapons(ObjectBase u) => u?._obp != null && u._obp._weaponSystems.Count > 0;

        public static string Summary(ObjectBase u)
        {
            if (u == null) return "";
            var sb = new StringBuilder(8);
            if (HasRadar(u)) sb.Append('R');
            if (HasSonar(u)) sb.Append('S');
            if (HasActiveSonar(u)) sb.Append('A');
            if (HasTowedSonar(u)) sb.Append('T');
            if (HasEsm(u)) sb.Append('E');
            if (HasEcm(u)) sb.Append('C');
            if (HasFlightDeck(u)) sb.Append('D');
            return sb.ToString();
        }

        // ── switching systems on ────────────────────────────────────────────



        /// <summary>Rounds/missiles left on the hull, by the game's own inventory.</summary>
        public static int AmmoLeft(ObjectBase unit)
        {
            if (unit == null) return 0;
            try
            {
                var dict = unit.GetAllAvailableAmmo();
                if (dict == null) return 0;
                int n = 0;
                foreach (var kv in dict)
                {
                    // Cannon rounds are not anti-ship stores: the keys are ammunition
                    // file names and the gun is e.g. wp_cal_23mm. Counting it kept a Q-5
                    // reporting ammo long after its bombs were gone, so it strafed a
                    // frigate forever instead of returning to base.
                    string an = kv.Key ?? "";
                    if (an.IndexOf("_cal_", System.StringComparison.OrdinalIgnoreCase) >= 0
                        || an.IndexOf("cannon", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    n += kv.Value;
                }
                return n;
            }
            catch { return 0; }
        }

        /// <summary>Fuel as a 0..1 fraction of capacity (1 when the hull burns none).</summary>
        public static float FuelFraction(ObjectBase unit)
        {
            if (unit == null) return 1f;
            try
            {
                var p = unit._obp;
                if (p == null) return 1f;
                if (unit._unlimitedFuel) return 1f;
                if (p._maxFuel <= 0f) return 1f;
                float f = p._currentFuelMass / p._maxFuel;
                return f < 0f ? 0f : (f > 1f ? 1f : f);
            }
            catch { return 1f; }
        }


        /// <summary>
        /// EMCON level / 辐射管制等级.
        ///
        /// Radar is not a light switch: radiating tells the enemy exactly where you
        /// are, so a force radiates only as much as the current task requires.
        ///
        ///   Passive  no active emission - listen (ESM/passive sonar) and manoeuvre
        ///   Search   search radars on - someone has to look for the enemy
        ///   Full     everything on, including fire-control - the shooting has started
        /// </summary>
        public enum Emcon { Passive, Search, Full }

        public static void SetEmcon(ObjectBase unit, Emcon level)
        {
            if (unit == null) return;
            var obp = unit._obp;
            if (obp == null) return;

            bool search = level >= Emcon.Search;
            bool full = level == Emcon.Full;

            try
            {
                foreach (var r in obp._surfaceSearchRadars) { if (search) r.Enable(); else r.Disable(); }
                foreach (var r in obp._airSearchRadars) { if (search) r.Enable(); else r.Disable(); }
                foreach (var r in obp._targetingRadarSystems) { if (full) r.Enable(); else r.Disable(); }

                // passive sonar radiates nothing and always stays on; active sonar is
                // a beacon, so it is only used when we are already searching hard
                foreach (var s in obp._sonarSystems) { try { s.Enable(); } catch { } }
                foreach (var s in obp._activeSonarSystems)
                {
                    try { if (search) s.Enable(); else s.Disable(); } catch { }
                }
                foreach (var s in obp._towedSonarSystems) { try { s.Enable(); } catch { } }

                unit.IsAirSearchRadarsOn.Value = search;
                unit.IsSurfaceSearchRadarsOn.Value = search;
                if (!search) { try { unit.setEMCON(true, false); } catch { } }
                else { try { unit.setEMCON(false, false); } catch { } }
            }
            catch { }
        }

        /// <summary>EMCON switch: turn every radar and sonar on or off for one hull.</summary>
        public static void SensorsOn(ObjectBase unit, bool on)
        {
            if (unit == null) return;
            if (on) { RadarsOn(unit); SonarOn(unit); return; }

            var obp = unit._obp;
            if (obp == null) return;
            try
            {
                foreach (var r in obp._airSearchRadars) { try { r.Disable(); } catch { } }
                foreach (var r in obp._surfaceSearchRadars) { try { r.Disable(); } catch { } }
                foreach (var r in obp._targetingRadarSystems) { try { r.Disable(); } catch { } }
                foreach (var s in obp._sonarSystems) { try { s.Disable(); } catch { } }
                foreach (var s in obp._activeSonarSystems) { try { s.Disable(); } catch { } }
                foreach (var s in obp._towedSonarSystems) { try { s.Disable(); } catch { } }
                unit.IsAirSearchRadarsOn.Value = false;
                unit.IsSurfaceSearchRadarsOn.Value = false;
                try { unit.setEMCON(true, false); } catch { }
            }
            catch { }
        }
        public static void RadarsOn(ObjectBase unit)
        {
            if (unit == null) return;
            try { unit.setEMCON(false, false); } catch { }
            var obp = unit._obp;
            if (obp == null) return;
            try
            {
                foreach (var r in obp._airSearchRadars) { try { r.Enable(); } catch { } }
                foreach (var r in obp._surfaceSearchRadars) { try { r.Enable(); } catch { } }
                foreach (var r in obp._targetingRadarSystems) { try { r.Enable(); } catch { } }
                unit.IsAirSearchRadarsOn.Value = true;
                unit.IsSurfaceSearchRadarsOn.Value = true;
            }
            catch { }
        }

        public static void SonarOn(ObjectBase unit)
        {
            var obp = unit?._obp;
            if (obp == null) return;
            try
            {
                foreach (var s in obp._sonarSystems) { try { s.Enable(); } catch { } }
                foreach (var s in obp._activeSonarSystems)
                {
                    try { s.Enable(); } catch { }
                    try { s._sonar.IsActive.Value = true; } catch { }
                }
                foreach (var s in obp._towedSonarSystems) { try { s.Enable(); } catch { } }
                unit.IsActiveSonarsOn.Value = true;
            }
            catch { }
        }

        public static void EsmOn(ObjectBase unit)
        {
            var obp = unit?._obp;
            if (obp == null) return;
            try { foreach (var s in obp._esmSystems) { try { s.Enable(); } catch { } } } catch { }
        }

        public static void EcmOn(ObjectBase unit)
        {
            var obp = unit?._obp;
            if (obp == null) return;
            try { foreach (var s in obp._ecmSystems) { try { s.Enable(); } catch { } } } catch { }
        }

        // ── mission -> systems ──────────────────────────────────────────────

        /// <summary>Put the systems a mission needs on the air.</summary>
        public static void EnableForTask(ObjectBase unit, TaskKind kind)
        {
            if (unit == null) return;

            // A unit left on Hold Fire will not shoot back when engaged; any mission
            // implies at least self-defence, so restore Tight before the task starts.
            try
            {
                if (unit.WeaponState.Value == ObjectBase.WeaponStatus.Hold)
                    unit.SetWeaponStatus(ObjectBase.WeaponStatus.Tight, false);
            }
            catch { }

            switch (kind)
            {
                case TaskKind.Recon:
                case TaskKind.AaPatrol:
                case TaskKind.Patrol:
                case TaskKind.Blockade:
                    RadarsOn(unit);
                    break;

                case TaskKind.AswPatrol:
                case TaskKind.AswBarrier:
                    RadarsOn(unit);
                    SonarOn(unit);
                    break;

                case TaskKind.StrikeSurface:
                case TaskKind.Intercept:
                    RadarsOn(unit);
                    break;

                case TaskKind.Shadow:
                    // passive first: ESM and the surface search set, no active sonar
                    RadarsOn(unit);
                    EsmOn(unit);
                    break;

                case TaskKind.Picket:
                case TaskKind.Screen:
                    RadarsOn(unit);
                    break;
            }
        }
    }
}