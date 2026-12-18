using System;
using System.Collections.Generic;
using SeaPower;
using SeaPowerTogether.Sim;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Group-level deployments / 编组协同部署.
    ///
    /// These are the "intent" orders: instead of picking one unit and one mission,
    /// the player names a group and a purpose - build an AAW net on the flank,
    /// lay an ASW barrier across a channel, blockade a line - and the commander
    /// works out each ship's station. That is the difference between telling a
    /// staff officer what to achieve and telling every helmsman where to point.
    /// </summary>
    public static class FormationDeploy
    {
        public enum Pattern
        {
            AawNet,        // 构建防空网络: fan out along a bearing, overlapping cover
            AswBarrier,    // 反潜屏障: abreast across a line
            BlockadeLine,  // 封锁线: abreast, patrol along the line
            EscortGroup,   // 伴随护航: trail a protected unit
        }

        /// <summary>
        /// Spread the group along one bearing from a centre point, one station per
        /// unit. This is the geometry behind an AAW net, an ASW barrier and a
        /// blockade line: the purpose only changes the mission each ship gets.
        /// </summary>
        public static int DeployAlong(List<ObjectBase> units, GeoPosition center, float bearingDeg,
            float startKm, float spacingKm, TaskKind mission, float stationRadiusKm)
        {
            if (units == null || units.Count == 0) return 0;

            double rad = bearingDeg * Math.PI / 180.0;
            double east = Math.Sin(rad);
            double north = Math.Cos(rad);

            int issued = 0;
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                if (u == null || u.IsDestroyed) continue;
                if (!AiCommander.IsSuitable(mission, u)) continue;

                double d = startKm + i * spacingKm;
                var station = AiCommander.Offset(center, east * d, north * d, 0);

                // A formation member's order lands on its leader; the rest follow
                // in formation, so we only need to issue to the resolved leader.
                var leader = AiCommander.ResolveLeader(u) ?? u;
                CommanderKeys.SubmitAt(mission, leader, null, station, stationRadiusKm, 0f, bearingDeg);
                issued++;
            }
            return issued;
        }

        /// <summary>AAW net: overlapping air-defence cover on one flank of the force.</summary>
        public static int AawNet(ObjectBase anchor, List<ObjectBase> units, GeoPosition fleetCenter,
            float bearingDeg, float spacingKm = 12f, float stationRadiusKm = 30f)
        {
            return DeployAlong(units, fleetCenter, bearingDeg, 20f, spacingKm, TaskKind.AaPatrol, stationRadiusKm);
        }

        /// <summary>ASW barrier: ships abreast across the bearing, watching a line.</summary>
        public static int AswBarrier(ObjectBase anchor, List<ObjectBase> units, GeoPosition center,
            float bearingDeg, float spacingKm = 8f, float lengthKm = 40f)
        {
            // centre the line on the point rather than starting from it
            float start = -(units != null ? units.Count - 1 : 0) * spacingKm / 2f;
            return DeployAlong(units, center, bearingDeg, start, spacingKm, TaskKind.AswPatrol, spacingKm);
        }

        /// <summary>Blockade line: same geometry, but the ships patrol the line instead of hunting.</summary>
        public static int BlockadeLine(ObjectBase anchor, List<ObjectBase> units, GeoPosition center,
            float bearingDeg, float spacingKm = 15f)
        {
            float start = -(units != null ? units.Count - 1 : 0) * spacingKm / 2f;
            return DeployAlong(units, center, bearingDeg, start, spacingKm, TaskKind.Blockade, spacingKm * 2f);
        }

        /// <summary>Escort: every escort unit trails the protected ship.</summary>
        public static int EscortGroup(List<ObjectBase> units, ObjectBase protectedUnit)
        {
            if (units == null || protectedUnit == null) return 0;
            int issued = 0;
            foreach (var u in units)
            {
                if (u == null || u.IsDestroyed || u == protectedUnit) continue;
                if (!AiCommander.IsSuitable(TaskKind.Escort, u)) continue;
                CommanderKeys.SubmitAt(TaskKind.Escort, u, protectedUnit, protectedUnit._geoPosition, 0f, 3f);
                issued++;
            }
            return issued;
        }

        public static string PatternName(Pattern p)
        {
            switch (p)
            {
                case Pattern.AawNet: return "构建防空网络";
                case Pattern.AswBarrier: return "反潜屏障";
                case Pattern.BlockadeLine: return "封锁线";
                default: return "伴随护航";
            }
        }
    }
}
