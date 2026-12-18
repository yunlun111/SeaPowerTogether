using System.Collections.Generic;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Battle plan / 作战阶段状态机.
    ///
    /// Autopilot used to re-derive a recommendation every 15 seconds and execute it,
    /// which meant two ideas could alternate forever: strike -&gt; "formation is
    /// spread" -&gt; rally -&gt; "no strike task" -&gt; strike. The logs showed exactly that
    /// loop, and it read as the AI "not knowing what it is doing".
    ///
    /// This replaces that with four phases a force can be in. A phase is entered once
    /// and keeps its orders until the situation has changed and stayed changed for a
    /// while (hysteresis), so tasking is not rewritten every tick.
    ///
    /// Phase choice follows the way surface actions are normally fought, and the way
    /// Command: Modern Operations models it (the AI follows an assigned mission rather
    /// than inventing a new one each minute):
    ///
    ///   Concentrate  no contact, force strung out   -> form up first
    ///   Advance      no contact, formed             -> patrol / recon forward
    ///   Engage       contact                        -> concentrate fire
    ///   Disengage    force badly hurt               -> break off
    /// </summary>
    public static class BattlePlan
    {
        public enum Phase { Idle, Concentrate, Advance, Engage, Disengage }

        public static Phase Current { get; private set; } = Phase.Idle;

        private static Phase _candidate = Phase.Idle;
        private static double _candidateSince;
        private static double _lastApplied = -100.0;

        /// <summary>Phase must look right for this long before it is adopted.</summary>
        private const double HysteresisSeconds = 300.0;   // game seconds

        /// <summary>Re-issue the current phase's orders at most this often.</summary>
        private const double RefreshSeconds = 600.0;      // game seconds

        public static string Label
        {
            get
            {
                switch (Current)
                {
                    case Phase.Concentrate: return "集结";
                    case Phase.Advance: return "推进";
                    case Phase.Engage: return "交战";
                    case Phase.Disengage: return "脱离";
                    default: return "待命";
                }
            }
        }

        public static void Reset()
        {
            Current = Phase.Idle;
            _candidate = Phase.Idle;
            _lastApplied = -100.0;
            _lastContactAt = -999.0;
        }

        public static void Tick()
        {
            var units = OwnUnits();
            if (units.Count == 0) { Reset(); return; }

            double now = GameTime.missionElapsedTime;
            Phase wanted = Decide(units);

            // nothing is in progress yet: act at once instead of waiting out the
            // hysteresis window, otherwise the first 45 seconds of every mission
            // pass with the fleet sitting still
            if (Current == Phase.Idle)
            {
                Current = wanted;
                _candidate = Phase.Idle;
                Apply(wanted, units);
                try { Plugin.Instance.Hud.Log("[阶段] " + Label); } catch { }
                try { Plugin.Log.LogInfo("[阶段] " + Label); } catch { }
                return;
            }

            if (wanted == Current)
            {
                _candidate = Phase.Idle;
                // keep the current phase alive: patrol legs run out, so re-issue rarely
                if (now - _lastApplied > RefreshSeconds) Refresh(Current);
                return;
            }

            if (wanted != _candidate)
            {
                _candidate = wanted;
                _candidateSince = now;
                return;
            }

            if (now - _candidateSince < HysteresisSeconds) return;

            Current = wanted;
            _candidate = Phase.Idle;
            Apply(wanted, units);
            try { Plugin.Instance.Hud.Log("[阶段] " + Label); } catch { }
            try { Plugin.Log.LogInfo("[阶段] " + Label); } catch { }
        }

        private static double _lastContactAt = -999.0;

        private static Phase Decide(List<ObjectBase> units)
        {
            bool contact = Ai.Adjutant.HasContact();
            double nowSec = GameTime.missionElapsedTime;
            if (contact) _lastContactAt = nowSec;
            // contacts flicker in and out of the plotting table; once the force has
            // been in contact, stay in the engaged frame of mind for a while
            bool engagedRecently = nowSec - _lastContactAt < 1200.0;   // 20 game minutes

            // a force that has lost most of its teeth breaks off, whatever the mission says
            int hurt = 0;
            foreach (var u in units) if (u._overallDamage >= 50f) hurt++;
            if (hurt > 0 && hurt >= units.Count / 2) return Phase.Disengage;

            if (!contact && !engagedRecently)
                return MaxSpread(units) > 50f ? Phase.Concentrate : Phase.Advance;

            return Phase.Engage;
        }

        private static void Apply(Phase phase, List<ObjectBase> units)
        {
            _lastApplied = GameTime.missionElapsedTime;
            // Rules of engagement follow the phase, the way a real force sets ROE for
            // the stage of an operation rather than for every individual hull:
            //   forming up / moving  -> tight (shoot back, do not start a fight)
            //   engaged              -> free (the order to fight has been given)
            //   breaking off         -> hold (stop shooting, get out)
            // EMCON follows the phase, not a blanket "sensors on". Radiating is a
            // beacon: search only while looking, everything on only once shooting
            // starts, and dark while breaking contact.
            switch (phase)
            {
                case Phase.Concentrate: CommanderKeys.SetEmconAll(UnitCapability.Emcon.Search); break;
                case Phase.Advance: CommanderKeys.SetEmconAll(UnitCapability.Emcon.Search); break;
                case Phase.Engage: CommanderKeys.SetEmconAll(UnitCapability.Emcon.Full); break;
                case Phase.Disengage: CommanderKeys.SetEmconAll(UnitCapability.Emcon.Passive); break;
            }

            switch (phase)
            {
                case Phase.Concentrate:
                    CommanderKeys.SetWeaponAll(ObjectBase.WeaponStatus.Tight);
                    CommanderKeys.DeployFor(TaskKind.Rally);
                    break;
                case Phase.Advance:
                    CommanderKeys.SetWeaponAll(ObjectBase.WeaponStatus.Tight);
                    CommanderKeys.DeployFor(TaskKind.Recon);
                    break;
                case Phase.Engage:
                    CommanderKeys.SetWeaponAll(ObjectBase.WeaponStatus.Free);
                    // With groups defined, each fights its own way: the coverage group
                    // keeps the air picture, the support group hunts submarines, the
                    // strike group goes after the surface contacts. Without groups the
                    // whole force strikes, as before.
                    if (TaskGroups.All.Count > 0)
                    {
                        foreach (var g in TaskGroups.All)
                        {
                            TaskKind kind;
                            switch (TaskGroups.EffectiveRole(g))
                            {
                                case TaskGroups.GroupRole.Guard: kind = TaskKind.Screen; break;
                                case TaskGroups.GroupRole.Cover: kind = TaskKind.AaPatrol; break;
                                case TaskGroups.GroupRole.Support: kind = TaskKind.AswPatrol; break;
                                default: kind = TaskKind.StrikeSurface; break;
                            }
                            CommanderKeys.DeployFor(kind, g);
                        }
                    }
                    else
                    {
                        CommanderKeys.DeployFor(TaskKind.StrikeSurface);
                    }
                    break;
                case Phase.Disengage:
                    CommanderKeys.SetWeaponAll(ObjectBase.WeaponStatus.Hold);
                    CommanderKeys.DeployFor(TaskKind.Evade);
                    break;
            }
        }

        /// <summary>
        /// Same-phase upkeep. Deliberately does NOT re-issue movement: a new waypoint
        /// every 90 s would keep clearing a ship's run-in or its evasion, which is the
        /// root of "the AI looks like it is not fighting". Only posture is maintained.
        /// </summary>
        private static void Refresh(Phase phase)
        {
            _lastApplied = GameTime.missionElapsedTime;
            if (phase == Phase.Engage)
                CommanderKeys.SetWeaponAll(ObjectBase.WeaponStatus.Free);
        }

        private static List<ObjectBase> OwnUnits()
        {
            var list = new List<ObjectBase>();
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return list;
            foreach (var u in tf.TaskforceObjects)
                if (u != null && !u.IsDestroyed) list.Add(u);
            return list;
        }

        private static float MaxSpread(List<ObjectBase> units)
        {
            float max = 0f;
            for (int i = 0; i < units.Count; i++)
                for (int j = i + 1; j < units.Count; j++)
                {
                    float d = AiCommander.DistanceKm(units[i]._geoPosition, units[j]._geoPosition);
                    if (d > max) max = d;
                }
            return max;
        }
    }
}