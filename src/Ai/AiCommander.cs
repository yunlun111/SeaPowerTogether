using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace SeaPowerTogether.Ai
{
    public enum TaskKind
    {
        None,
        // 防空 / ПВО
        AaPatrol,
        // 反潜 / ПЛО
        AswPatrol,
        AswBarrier,
        // 反舰 / ПКО
        StrikeSurface,
        Intercept,
        // 对陆
        StrikeLand,
        // 警戒封锁
        Screen,
        Picket,
        Escort,
        Blockade,
        // 侦察跟踪
        Recon,
        Shadow,
        // 机动保障
        Patrol,
        Hold,
        Evade,
        Rtb,
        Rally,       // 会合 / 向编队靠拢
        // 撤离 / extract to the mission's marked area
        Extract,
    }

    /// <summary>
    /// Delegation layer / 委托 AI.
    ///
    /// The player keeps the strategic picture and hands a unit a standing job
    /// written in the vocabulary a naval staff would use - patrol a sector, screen
    /// a high-value unit, stand radar picket, shadow a contact, run for home. The
    /// commander then issues waypoints the game's own navigation and engagement
    /// AI already knows how to execute, re-issuing only when the job's next step
    /// is due. It supplies intent, never rumour: everything it reads comes from
    /// the plotting table the player can see.
    ///
    /// Task vocabulary follows the usual NATO/USN mission set: ASW/ASUW/AAW
    /// screens, picket stations, blockade lines, shadowing, interception, CAP.
    /// </summary>
    public static class AiCommander
    {
        public sealed class Job
        {
            public int UnitId;
            public TaskKind Kind;
            public GeoPosition Center;
            public float RadiusKm;
            public int SubjectUnitId;   // protected unit / shadowed contact
            public float StandOffKm;    // track / picket distance
            public float BearingDeg;    // picket bearing
            public float LineBearingDeg;// ASW barrier line bearing
            public float LineLengthKm;  // ASW barrier line length
            public double NextIssuedAt;
            public double StartedAt;
            public string Label = "";
            /// <summary>Target the hull was last vectored at, so it is not re-vectored every tick.</summary>
            public int EngagedTargetId;

            /// <summary>Throttle for per-aircraft diagnostics.</summary>
            public double NextLogAt;
            /// <summary>Separate throttle for run-level aircraft logging.</summary>
            public double AirLogAt;
            public int LastAmmo;
            /// <summary>Live waypoint task, kept so the engine telegraph can be re-applied.</summary>
            public object Wpt;
            /// <summary>When the hull first failed to make way, for stuck detection.</summary>
            public double StuckSince;
            /// <summary>Execution status shown in the panel (blocked / no target).</summary>
            public string Status = "";
            public string UnitName = "";
            public float LastDistanceKm;
            public int PatrolStep;
        }

        private static readonly Dictionary<int, Job> Jobs = new Dictionary<int, Job>();
        private static readonly System.Random Rng = new System.Random(20261021);
        private static float _tickAccum;
        private static readonly System.Collections.Generic.HashSet<int> _ammoDumped = new System.Collections.Generic.HashSet<int>();
        private static double _extractCheckAt;
        private static bool _extractDumped;

        public static bool HasJob(int unitId) => Jobs.ContainsKey(unitId);
        public static Job GetJob(int unitId) => Jobs.TryGetValue(unitId, out var j) ? j : null;
        public static IEnumerable<Job> All => Jobs.Values;

        // ── assignment ───────────────────────────────────────────────────────

        public static void AssignPatrol(ObjectBase unit, GeoPosition center, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.Patrol, Center = center, RadiusKm = radiusKm, Label = "巡逻 patrol r=" + radiusKm.ToString("0") + "km" });

        public static void AssignRecon(ObjectBase unit, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.Recon, Center = unit._geoPosition, RadiusKm = radiusKm, Label = "侦察 recon r=" + radiusKm.ToString("0") + "km" });

        public static void AssignScreen(ObjectBase unit, ObjectBase protectedUnit, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.Screen, SubjectUnitId = protectedUnit.UniqueID, Center = protectedUnit._geoPosition, RadiusKm = radiusKm, Label = "屏护 screen " + protectedUnit.name });

        public static void AssignEscort(ObjectBase unit, ObjectBase subject)
            => Assign(unit, new Job { Kind = TaskKind.Escort, SubjectUnitId = subject.UniqueID, Center = subject._geoPosition, RadiusKm = 3f, Label = "护航 escort " + subject.name });

        public static void AssignPicket(ObjectBase unit, ObjectBase protectedUnit, float bearingDeg, float distanceKm)
            => Assign(unit, new Job { Kind = TaskKind.Picket, SubjectUnitId = protectedUnit.UniqueID, Center = protectedUnit._geoPosition, BearingDeg = bearingDeg, StandOffKm = distanceKm, Label = "雷达哨 picket " + bearingDeg.ToString("0") + "°/" + distanceKm.ToString("0") + "km" });

        public static void AssignBlockade(ObjectBase unit, GeoPosition center, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.Blockade, Center = center, RadiusKm = radiusKm, Label = "封锁 blockade r=" + radiusKm.ToString("0") + "km" });

        public static void AssignHold(ObjectBase unit)
            => Assign(unit, new Job { Kind = TaskKind.Hold, Center = unit._geoPosition, Label = "驻守 hold" });

        public static void AssignEvade(ObjectBase unit)
            => Assign(unit, new Job { Kind = TaskKind.Evade, Center = unit._geoPosition, Label = "规避脱离 evade" });

        public static void AssignRtb(ObjectBase unit)
            => Assign(unit, new Job { Kind = TaskKind.Rtb, Label = "返航 RTB" });

        public static void AssignShadow(ObjectBase unit, ObjectBase contact)
            => Assign(unit, new Job { Kind = TaskKind.Shadow, SubjectUnitId = contact.UniqueID, StandOffKm = 20f, Label = "跟踪监视 shadow " + contact.name });

        public static void AssignIntercept(ObjectBase unit, ObjectBase target)
            => Assign(unit, new Job { Kind = TaskKind.Intercept, SubjectUnitId = target.UniqueID, StandOffKm = 40f, Label = "拦截 intercept " + target.name });

        public static void AssignStrikeSurface(ObjectBase unit, ObjectBase target)
            => Assign(unit, new Job { Kind = TaskKind.StrikeSurface, SubjectUnitId = target.UniqueID, Label = "反舰突击 ASUW " + target.name });

        public static void AssignStrikeLand(ObjectBase unit, ObjectBase target)
            => Assign(unit, new Job { Kind = TaskKind.StrikeLand, SubjectUnitId = target.UniqueID, Label = "对陆攻击 strike " + target.name });

        public static void AssignAswPatrol(ObjectBase unit, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.AswPatrol, Center = unit._geoPosition, RadiusKm = radiusKm, Label = "反潜巡逻 ASW r=" + radiusKm.ToString("0") + "km" });

        public static void AssignAaPatrol(ObjectBase unit, float radiusKm)
            => Assign(unit, new Job { Kind = TaskKind.AaPatrol, Center = unit._geoPosition, RadiusKm = radiusKm, Label = "防空巡逻 AAW r=" + radiusKm.ToString("0") + "km" });

        public static void AssignAswBarrier(ObjectBase unit, float lengthKm)
            => Assign(unit, new Job { Kind = TaskKind.AswBarrier, Center = unit._geoPosition, RadiusKm = lengthKm / 2f, LineLengthKm = lengthKm, Label = "反潜警戒线 ASW barrier " + lengthKm.ToString("0") + "km" });

        private static void Assign(ObjectBase unit, Job job)
        {
            if (unit == null) return;
            job.UnitId = unit.UniqueID;
            job.UnitName = unit.name ?? "";
            job.StartedAt = GameTime.missionElapsedTime;
            job.NextIssuedAt = 0;
            Jobs[unit.UniqueID] = job;
            Plugin.Log.LogInfo("[AI] " + job.Label + " -> " + unit.name);
        }


        /// <summary>
        /// Single entry point for a mission order, whether it was issued locally
        /// or arrived from a guest as an AiTask command. Every doctrine maps onto
        /// the same TaskKind set, so the behaviour behind a mission never depends
        /// on the staff language that names it.
        /// </summary>
        public static void ApplyTask(TaskKind kind, ObjectBase unit, ObjectBase subject,
            GeoPosition center, float radius, float standOff, float bearing)
        {
            if (unit == null || kind == TaskKind.None) return;
            var job = new Job
            {
                Kind = kind,
                Center = center,
                RadiusKm = radius,
                SubjectUnitId = subject != null ? subject.UniqueID : 0,
                StandOffKm = standOff,
                BearingDeg = bearing,
                LineBearingDeg = bearing,
                LineLengthKm = Math.Max(10f, radius * 2f),
            };
            // Search missions need eyes open and a sector wide enough to find
            // anything: an airframe covers tens of miles, a surface ship a few.
            if (kind == TaskKind.Recon || kind == TaskKind.AswPatrol || kind == TaskKind.AaPatrol)
            {
                if (unit.IsAirUnit) radius = Math.Max(radius, 60f);
                else if (unit._type == ObjectBase.ObjectType.Submarine) radius = Math.Max(radius, 20f);
                else radius = Math.Max(radius, 30f);
            }

            // every mission declares which of the hull's systems it needs on
            UnitCapability.EnableForTask(unit, kind);

            job.Label = LabelFor(kind, subject, radius);
            Assign(ResolveLeader(unit) ?? unit, job);
        }

        private static string LabelFor(TaskKind kind, ObjectBase subject, float radius)
        {
            string s = subject != null ? subject.name : "";
            switch (kind)
            {
                case TaskKind.AaPatrol: return "防空巡逻 AAW";
                case TaskKind.AswPatrol: return "反潜巡逻 ASW";
                case TaskKind.AswBarrier: return "反潜警戒线 ASW barrier";
                case TaskKind.StrikeSurface: return "反舰突击 ASUW";
                case TaskKind.Intercept: return "拦截 intercept";
                case TaskKind.StrikeLand: return "对陆攻击 strike";
                case TaskKind.Screen: return "编队警戒 screen " + s;
                case TaskKind.Picket: return "前出警戒 picket " + s;
                case TaskKind.Escort: return "伴随护航 escort " + s;
                case TaskKind.Blockade: return "海上封锁 blockade";
                case TaskKind.Recon: return "区域侦察 recon";
                case TaskKind.Shadow: return "跟踪监视 shadow " + s;
                case TaskKind.Patrol: return "区域巡逻 patrol";
                case TaskKind.Rally: return "会合 rally";
                case TaskKind.Extract: return "撤离 extract";
                case TaskKind.Hold: return "待机 hold";
                case TaskKind.Evade: return "脱离 disengage";
                case TaskKind.Rtb: return "返航 RTB";
                default: return kind.ToString();
            }
        }

        // ── command scope / 指挥范围 ─────────────────────────────────────────

        public enum Scope
        {
            Single,     // 单舰
            Formation,  // 编队
            Taskforce,  // 全任务组
        }

        /// <summary>Own units inside the requested scope, air and sub-surface included.</summary>
        public static List<ObjectBase> UnitsInScope(Scope scope, ObjectBase anchor)
        {
            var list = new List<ObjectBase>();
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null)
            {
                if (anchor != null) list.Add(anchor);
                return list;
            }

            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                switch (scope)
                {
                    case Scope.Single:
                        if (u == anchor) list.Add(u);
                        break;
                    case Scope.Formation:
                        if (anchor != null && anchor.Formation != null && u.Formation == anchor.Formation) list.Add(u);
                        break;
                    default:
                        list.Add(u);
                        break;
                }
            }
            if (list.Count == 0 && anchor != null) list.Add(anchor);
            return list;
        }

        /// <summary>
        /// Whether a mission makes sense for a unit type. Aircraft cannot hold a
        /// station on the water, submarines cannot stand a radar picket, and an
        /// aircraft cannot blockade a strait - filtering here keeps a formation
        /// order from handing every unit a job it cannot do.
        /// </summary>
        public static bool IsSuitable(TaskKind kind, ObjectBase unit)
        {
            if (unit == null) return false;
            var t = unit._type;
            bool air = t == ObjectBase.ObjectType.Aircraft || t == ObjectBase.ObjectType.Helicopter;
            bool helo = t == ObjectBase.ObjectType.Helicopter;
            bool sub = t == ObjectBase.ObjectType.Submarine;

            // Aircraft are not interchangeable: a fighter sent to bomb a SAM site
            // cannot hurt it, and an attack aircraft sent to intercept fighters burns
            // its sortie for nothing. Dispatch by the roles the unit data declares.
            if (air && unit._obp != null)
            {
                try
                {
                    var roles = unit._obp._unitRoles;
                    if (roles != null)
                    {
                        bool fighter = roles.Contains(ObjectBaseParameters.UnitRoles.Fighter)
                                    || roles.Contains(ObjectBaseParameters.UnitRoles.AAW);
                        bool striker = roles.Contains(ObjectBaseParameters.UnitRoles.Attack)
                                    || roles.Contains(ObjectBaseParameters.UnitRoles.Bomber)
                                    || roles.Contains(ObjectBaseParameters.UnitRoles.ASuW);
                        bool aswRole = roles.Contains(ObjectBaseParameters.UnitRoles.ASW);
                        if ((kind == TaskKind.StrikeSurface || kind == TaskKind.StrikeLand) && fighter && !striker) return false;
                        // A maritime reconnaissance aircraft (Tu-95RT, Orion, etc.) has
                        // no anti-ship stores. Sending it to ASUW made it strafe a frigate
                        // with its cannon for the rest of the sortie.
                        bool reconOnly = roles.Contains(ObjectBaseParameters.UnitRoles.Recon) && !striker;
                        if ((kind == TaskKind.StrikeSurface || kind == TaskKind.StrikeLand) && reconOnly) return false;
                        if (kind == TaskKind.AaPatrol && striker && !fighter) return false;
                        if (kind == TaskKind.AswPatrol && !aswRole && !helo) return false;
                    }
                }
                catch { }
            }

            switch (kind)
            {
                case TaskKind.AaPatrol: return air || !sub;
                case TaskKind.AswPatrol: return !air || helo;
                case TaskKind.AswBarrier: return !air;
                case TaskKind.Screen: return !air;
                case TaskKind.Picket: return !air && !sub;
                case TaskKind.Blockade: return !air;
                case TaskKind.Hold: return !air;
                // Airframes do not "close up" on a surface formation: following a
                // moving station is exactly the holding pattern the player sees
                case TaskKind.Rally: return !air;
                case TaskKind.Extract: return true;
                case TaskKind.Escort: return !air;
                case TaskKind.Rtb: return true;
                case TaskKind.Evade: return true;
                case TaskKind.Intercept: return true;
                case TaskKind.Shadow: return true;
                case TaskKind.StrikeSurface: return true;
                case TaskKind.StrikeLand: return air || !sub;
                case TaskKind.Recon: return true;
                case TaskKind.Patrol: return true;
                default: return true;
            }
        }

        /// <summary>Best default mission for an idle unit, used by auto-delegate.</summary>
        public static TaskKind DefaultMissionFor(ObjectBase unit)
        {
            if (unit == null) return TaskKind.None;
            switch (unit._type)
            {
                case ObjectBase.ObjectType.Aircraft: return TaskKind.AaPatrol;
                case ObjectBase.ObjectType.Helicopter: return TaskKind.AswPatrol;
                case ObjectBase.ObjectType.Submarine: return TaskKind.AswPatrol;
                default: return TaskKind.Patrol;
            }
        }


        /// <summary>True once an air unit is actually in the air (a runway or deck aircraft is not).</summary>
        public static bool Airborne(ObjectBase unit)
        {
            if (unit == null) return false;
            try { return unit.transform.position.y > 5f; }
            catch { return false; }
        }
        private static double _lastAutoDelegate;

        /// <summary>
        /// Gives every idle own unit a standing job so the player does not have to
        /// re-issue the same six orders every few minutes. Host/single-player only;
        /// a unit the player has explicitly tasked is never overridden.
        /// </summary>
        public static void AutoDelegateTick(bool enabled)
        {
            if (!enabled) return;
            if (Plugin.Instance != null && Plugin.Instance.Net.IsRunning && !Plugin.Instance.Net.IsHost) return;
            double now = GameTime.missionElapsedTime;
            if (now > _extractCheckAt)
            {
                _extractCheckAt = now + 30;
                TryAssignExtract();
                TryScanObjectives();
            }
            if (now - _lastAutoDelegate < 10.0) return;
            _lastAutoDelegate = now;

            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return;

            int assigned = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                // a formation member's job lives under its leader, so asking about the
                // member alone would re-task the whole formation every ten seconds
                var leader = ResolveLeader(u) ?? u;
                if (Jobs.ContainsKey(leader.UniqueID)) continue;
                if (u.IsAirUnit && !Airborne(u)) continue;   // runway/deck aircraft cannot take a station
                var kind = DefaultMissionFor(u);
                if (!IsSuitable(kind, u)) continue;
                float radius = kind == TaskKind.AaPatrol ? 40f
                    : u._type == ObjectBase.ObjectType.Submarine ? 15f
                    : 10f;
                ApplyTask(kind, u, null, u._geoPosition, radius, 0f, 0f);
                assigned++;
            }
            if (assigned > 0) Plugin.Log.LogInfo("[AI] auto-delegate assigned " + assigned + " idle units");
        }

        /// <summary>
        /// A member of a formation follows its leader's station; ordering the
        /// member itself fights the formation logic and the ship never really
        /// moves. Orders land on the leader instead, and the formation follows.
        /// </summary>
        public static ObjectBase ResolveLeader(ObjectBase unit)
        {
            if (unit == null) return null;
            var formation = unit.Formation;
            if (formation == null || unit.IsFormationLeader) return unit;

            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return unit;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                if (u.Formation == formation && u.IsFormationLeader) return u;
            }
            return unit;
        }

        /// <summary>
        /// Turn a unit's search sets on. setEMCON(false) only clears the EMCON flag -
        /// it disables the sensors when set but never re-enables them - so the radars
        /// (and active sonar) have to be switched on individually.
        /// </summary>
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
                unit.IsAirSearchRadarsOn.Value = true;
                unit.IsSurfaceSearchRadarsOn.Value = true;
            }
            catch { }
        }

        /// <summary>Compact radar state for the fleet list: A<on>/<total> S<on>/<total>.</summary>
        public static string RadarShort(ObjectBase unit)
        {
            if (unit == null) return "";
            var obp = unit._obp;
            if (obp == null) return "";
            int air = 0, airOn = 0, surf = 0, surfOn = 0;
            try
            {
                foreach (var r in obp._airSearchRadars) { air++; if (r.IsOn.Value) airOn++; }
                foreach (var r in obp._surfaceSearchRadars) { surf++; if (r.IsOn.Value) surfOn++; }
            }
            catch { return ""; }
            return "A" + airOn + "/" + air + " S" + surfOn + "/" + surf;
        }

        /// <summary>Diagnostic: which search sets a unit carries and whether they are on.</summary>
        public static string RadarReport(ObjectBase unit)
        {
            if (unit == null) return "null";
            var obp = unit._obp;
            if (obp == null) return unit.name + " no params";
            int air = 0, surf = 0, on = 0;
            try
            {
                foreach (var r in obp._airSearchRadars) { air++; if (r.IsOn.Value) on++; }
                foreach (var r in obp._surfaceSearchRadars) { surf++; if (r.IsOn.Value) on++; }
            }
            catch { }
            return unit.name + " air=" + air + " surf=" + surf + " on=" + on + " emcon=" + unit.Emcon.Value;
        }

        /// <summary>Geometric centre of the other own units, used by Rally.</summary>
        public static GeoPosition? FleetCentre(ObjectBase except)
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return null;
            double lat = 0, lon = 0, h = 0;
            int n = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                if (except != null && u == except) continue;
                var g = u._geoPosition;
                lat += g._latitude; lon += g._longitude; h += g._height;
                n++;
            }
            if (n == 0) return null;
            return new GeoPosition(lat / n, lon / n, h / n);
        }

        /// <summary>
        /// Put a target into the unit's own engagement queue using whatever ammunition
        /// it carries. Without this the hull/aircraft merely flew near the contact and
        /// left the shooting to chance.
        /// </summary>
        public static bool TryEngage(ObjectBase unit, ObjectBase target)
        {
            if (unit == null || target == null) return false;
                // Neutral hulls are not valid targets. Several scenarios list neutral
                // vessels/aircraft under a Civil defeat trigger (Valuable Target), so
                // shooting one ends the run even though the AI saw an unowned contact.
                try
                {
                    if (!target.IsEnemyObject && !ObjectiveTargets.Contains(target.UniqueID))
                        return false;
                }
                catch { }

                // Civilian shipping is normally off limits: several scenarios fail the
                // player outright for harming it (NoHarmToCivil / Civil). The exception
                // is a hull the mission itself names as MissionTarget=Destroy - Valuable
                // Target marks its freighter civilian-prefixed but requires sinking it.
                try
                {
                    bool objTarget = ObjectiveTargets.Contains(target.UniqueID);
                    if (!objTarget)
                    {
                        var rolesC = target._obp?._unitRoles;
                        if (rolesC != null)
                        {
                            if (rolesC.Contains(ObjectBaseParameters.UnitRoles.Merchant)
                                || rolesC.Contains(ObjectBaseParameters.UnitRoles.SmallCivilian)
                                || rolesC.Contains(ObjectBaseParameters.UnitRoles.Passenger))
                                return false;
                        }
                    }
                }
                catch { }


            // Right store for the target class: torpedoes / depth charges / ASW rockets
            // against a submarine, bombs / rockets / anti-ship missiles against a hull.
            bool vsSub = target._type == ObjectBase.ObjectType.Submarine;
            bool vsAir = target._type == ObjectBase.ObjectType.Aircraft
                || target._type == ObjectBase.ObjectType.Helicopter;
                if (unit.IsAirUnit && !_ammoDumped.Contains(unit.UniqueID))
                {
                    _ammoDumped.Add(unit.UniqueID);
                    try
                    {
                        var all = unit.GetAllAvailableAmmo();
                        if (all != null)
                        {
                            string dump = "";
                            foreach (var kv in all) dump += kv.Key + "=" + kv.Value + " ";
                            Plugin.AirDiag("[Ammo] " + unit.name + " 全部: " + dump);
                        }
                        var obpD = unit._obp;
                        if (obpD?._weaponSystems != null)
                        {
                            foreach (var wsd in obpD._weaponSystems)
                            {
                                try
                                {
                                    var ad = wsd.getOnWeaponAmmunition();
                            // per-store detail: name, type, night capability, count
                            try
                            {
                                var fL = typeof(WeaponSystemHardpoint).GetField("_loadedAmmunition",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                                foreach (var wsL in obpD._weaponSystems)
                                {
                                    if (!(wsL is WeaponSystemHardpoint hpL)) continue;
                                    var dictL = fL?.GetValue(hpL) as System.Collections.Generic.Dictionary<Ammunition, int>;
                                    if (dictL == null) continue;
                                    foreach (var kvL in dictL)
                                    {
                                        var apL = kvL.Key?._ap;
                                        Plugin.AirDiag("[Ammo] " + unit.name + " 挂载 "
                                            + (apL?._ammunitionFileName ?? "?")
                                            + " 类型=" + (apL != null ? apL._type.ToString() : "?")
                                            + " 夜视=" + (apL != null ? apL._nightVisionLevel.ToString("F2") : "?")
                                            + " 数量=" + kvL.Value);
                                    }
                                }
                            }
                            catch { }

                                    Plugin.AirDiag("[Ammo] " + unit.name + " " + wsd.GetType().Name
                                        + " -> " + (ad?._ap?._ammunitionFileName ?? "null")
                                        + " 类型=" + (ad?._ap != null ? ad._ap._type.ToString() : "?"));
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }

            try
            {
                // Prefer a stand-off weapon over the gun. The first weapon on a Q-5 is
                // its 23 mm cannon (222 rounds), and an EngageTask for cannon ammo makes
                // the aircraft "engage" a ship 15 km away - it cannot, so it orbits at
                // altitude forever. Bombs / rockets / missiles are what actually attack
                // a surface target from the air.
                // The hardpoint is the only place that knows what the aircraft actually
                // carries: WeaponSystem.getOnWeaponAmmunition() returns the gun round that
                // happens to be chambered, so an EngageTask built from it sends a Q-5 with
                // six 100 kg bombs to strafe a ship with its cannon. Read the loaded
                // ammunition on each hardpoint and prefer the stand-off stores.
                string ammo = null;
                // At night the aircraft cannot aim bombs, rockets or visually guided
                // missiles (no night sensor), but a cannon is a direct-fire weapon and
                // still bears. Pick the gun at night and the stand-off stores by day.
                bool nightNow = CannotStrikeAtNight();
                if (nightNow)
                {
                    var obpN = unit._obp;
                    // pass 1: night-capable stand-off stores on the hardpoints
                    try
                    {
                        var fLoadN = typeof(WeaponSystemHardpoint).GetField("_loadedAmmunition",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        if (obpN?._weaponSystems != null)
                        {
                            foreach (var wsH in obpN._weaponSystems)
                            {
                                if (!(wsH is WeaponSystemHardpoint hpH)) continue;
                                var dictH = fLoadN?.GetValue(hpH) as System.Collections.Generic.Dictionary<Ammunition, int>;
                                if (dictH == null) continue;
                                foreach (var kvH in dictH)
                                {
                                    if (kvH.Value <= 0) continue;
                                    var apH = kvH.Key?._ap;
                                    if (apH == null) continue;
                                    if (apH._nightVisionLevel <= 0f) continue;
                                    var tH = apH._type;
                                    bool okH = vsSub
                                        ? (tH == Ammunition.Type.Torpedo || tH == Ammunition.Type.RBU
                                           || tH == Ammunition.Type.ASROC || tH == Ammunition.Type.AirDepthCharge)
                                        : vsAir
                                        ? (tH == Ammunition.Type.Missile)
                                        : (tH == Ammunition.Type.Bomb || tH == Ammunition.Type.AerialRocket
                                           || tH == Ammunition.Type.Missile || tH == Ammunition.Type.Torpedo);
                                    if (okH)
                                    {
                                        ammo = apH._ammunitionFileName;
                                        break;
                                    }
                                }
                                if (ammo != null) break;
                            }
                        }
                    }
                    catch { }

                    if (obpN?._weaponSystems != null)
                    {
                        foreach (var wsN in obpN._weaponSystems)
                        {
                        if (ammo != null) break;   // already picked a night-capable store
                            if (wsN is WeaponSystemHardpoint) continue;
                            try
                            {
                                var aN = wsN.getOnWeaponAmmunition();
                                if (aN?._ap != null && !string.IsNullOrEmpty(aN._ap._ammunitionFileName))
                                {
                                    ammo = aN._ap._ammunitionFileName;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }

                try
                {
                    var fLoaded = typeof(WeaponSystemHardpoint).GetField("_loadedAmmunition",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var obpA = unit._obp;
                    if (obpA?._weaponSystems != null)
                    {
                        foreach (var ws in obpA._weaponSystems)
                        {
                            if (!(ws is WeaponSystemHardpoint hp)) continue;
                            var dict = fLoaded?.GetValue(hp) as System.Collections.Generic.Dictionary<Ammunition, int>;
                            if (dict == null) continue;
                            foreach (var kv in dict)
                            {
                            if (ammo != null) break;   // night pick already made (cannon)
                                if (kv.Value <= 0) continue;
                                var ap = kv.Key?._ap;
                                if (ap == null) continue;
                                var t = ap._type;
                                bool ok = vsSub
                                    ? (t == Ammunition.Type.Torpedo || t == Ammunition.Type.RBU
                                       || t == Ammunition.Type.ASROC || t == Ammunition.Type.AirDepthCharge)
                                    : vsAir
                                    ? (t == Ammunition.Type.Missile)
                                    : (t == Ammunition.Type.Bomb || t == Ammunition.Type.AerialRocket
                                       || t == Ammunition.Type.Missile || t == Ammunition.Type.Torpedo);
                                if (ok)
                                {
                                    ammo = ap._ammunitionFileName;
                                    break;
                                }
                            }
                            if (ammo != null) break;
                        }
                    }
                }
                catch { }

                // fall back to whatever the weapon reports (a gun round on an escort)
                // Daylight fallback: an aircraft whose hardpoints carry nothing usable
                // (pure gun fighter, or stores already gone) should still fight with its
                // cannon rather than silently skipping the engagement.
                if (ammo == null)
                // Against a hull or a submarine only a proper weapon kills it. Without
                // one the airframe would strafe a frigate with cannon until its fuel ran
                // out. Decline the engagement so the commander can re-task it.
                if (!vsAir) return false;
                {
                    var obpG = unit._obp;
                    if (obpG?._weaponSystems != null)
                    {
                        foreach (var wsG in obpG._weaponSystems)
                        {
                            if (wsG is WeaponSystemHardpoint) continue;
                            try
                            {
                                var aG = wsG.getOnWeaponAmmunition();
                                if (aG?._ap != null && !string.IsNullOrEmpty(aG._ap._ammunitionFileName))
                                {
                                    ammo = aG._ap._ammunitionFileName;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }

                if (ammo == null) return false;

                unit.AddEngageTask(new EngageTask(ammo, target, unit, 1, 0, false, false));
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[AI] engage failed on " + unit.name + ": " + e.Message);
                return false;
            }
        }

        public static void Clear(ObjectBase unit)
        {
            if (unit != null) Jobs.Remove(unit.UniqueID);
        }

        public static void ClearAll() => Jobs.Clear();

        /// <summary>
        /// The game says so itself: without a night sensor, bombs, rockets, cannon and
        /// visually guided missiles cannot be aimed at night or in bad weather. The 1974
        /// scenario starts at 20:30, so aircraft sent on ASUW orbit the target all night -
        /// they are not broken, there is simply nothing they can aim with.
        /// </summary>
        public static bool CannotStrikeAtNight()
        {
            try
            {
                var env = global::SeaPower.Singleton<global::SeaPower.Environment>.InstanceExists(false)
                    ? global::SeaPower.Singleton<global::SeaPower.Environment>.Instance : null;
                if (env == null) return false;
                int h = env.Hour;
                return h >= 19 || h < 6;
            }
            catch { return false; }
        }

        /// <summary>
        /// Defensive countermeasures: pop chaff when a hostile missile is closing.
        /// The game exposes WeaponSystemChaff.launchChaff() and readyToLaunch();
        /// nothing in the mod was calling them, so every hull rode out missile
        /// attacks with its launchers loaded.
        /// </summary>
        public static void AutoChaff(ObjectBase unit)
        {
            try
            {
                if (unit == null || unit.IsDestroyed) return;
                var obp = unit._obp;
                if (obp?._weaponSystems == null) return;
                var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
                if (om?._listOfAllUnits == null) return;
                var here = unit._geoPosition;
                bool threat = false;
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null || u.IsDestroyed || u == unit) continue;
                    if (u._taskforce == unit._taskforce) continue;
                    if (u._type != ObjectBase.ObjectType.Missile) continue;
                    if (DistanceKm(here, u._geoPosition) < 6f) { threat = true; break; }
                }
                if (!threat) return;
                foreach (var ws in obp._weaponSystems)
                {
                    if (ws is WeaponSystemChaff chaff && chaff.readyToLaunch())
                    {
                        chaff.launchChaff();
                        break;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Missions of the "reach the marked area" family only declare victory when a
        /// named unit is inside a circle. Read those live triggers and hand the listed
        /// units an Extract job so the AI actually sails there.
        /// </summary>
        /// <summary>Units the mission says must be destroyed to win.</summary>
        public static readonly System.Collections.Generic.HashSet<int> ObjectiveTargets = new System.Collections.Generic.HashSet<int>();

        private static double _objectiveScanAt;
        private static bool _objectiveDumped;

        private static void TryScanObjectives()
        {
            try
            {
                var mm = Singleton<MissionManager>.InstanceExists(false) ? Singleton<MissionManager>.Instance : null;
                if (mm?._triggers == null) return;
                int found = 0;
                foreach (var t in mm._triggers)
                {
                    // Only triggers that hand victory to US describe targets we must
                    // destroy. A trigger that hands victory to the other side names
                    // units that must survive (see TryAssignExtract), so skip those.
                    if (t == null || !t._victory.enabled) continue;
                    if (t._victory.taskforce != null && t._victory.taskforce != Globals._playerTaskforce) continue;
                    if (t.Conditions == null) continue;
                    foreach (var c in t.Conditions)
                    {
                        if (c == null || c._type != Trigger.TriggerType.UnitDestroyed) continue;
                        if (c._conditionUnits == null) continue;
                        foreach (var u in c._conditionUnits)
                        {
                            if (u == null || u.IsDestroyed) continue;
                            if (ObjectiveTargets.Add(u.UniqueID))
                            {
                                found++;
                                if (!_objectiveDumped)
                                    Plugin.AirDiag("[Objective] 胜利目标 " + u.name);
                            }
                        }
                    }
                }
                if (found > 0) _objectiveDumped = true;
            }
            catch { }
        }

        private static void TryAssignExtract()
        {
            try
            {
                var mm = Singleton<MissionManager>.InstanceExists(false) ? Singleton<MissionManager>.Instance : null;
                if (mm?._triggers == null) return;

                if (!_extractDumped)
                {
                    _extractDumped = true;
                    foreach (var td in mm._triggers)
                    {
                        if (td == null) continue;
                        Plugin.AirDiag("[Extract] trigger " + td._type + " Conditions=" + (td.Conditions != null ? td.Conditions.Count : -1));
                        if (td.Conditions != null)
                            foreach (var cd in td.Conditions)
                                if (cd != null)
                                    Plugin.AirDiag("[Extract]   cond " + cd._type
                                        + " enabled=" + cd._conditionPosition.enabled
                                        + " units=" + (cd._conditionUnits != null ? cd._conditionUnits.Count : -1));
                    }
                }

                // Conditions live in Trigger.Conditions (ObservableCollection<Condition>),
                // not in _conditionTriggers: the ini's Condition_Condition1_* keys are
                // parsed into Condition objects there. Each Condition carries its own
                // world-space _conditionPosition and the units it names.
                foreach (var t in mm._triggers)
                {
                    if (t == null || t.Conditions == null) continue;
                    try
                    {
                        Plugin.AirDiag("[Trig] vic=" + (t._victory.enabled ? "Y" : "N")
                            + " tfNull=" + (t._victory.taskforce == null ? "Y" : "N")
                            + " tfIsPlayer=" + (t._victory.taskforce != null && t._victory.taskforce == Globals._playerTaskforce ? "Y" : "N")
                            + " fail=" + (t._objectivesToFail != null ? t._objectivesToFail.Count : -1)
                            + " conds=" + t.Conditions.Count);
                    }
                    catch { }
                    // A trigger that hands VICTORY to someone else is one we must
                    // avoid firing. The UnitDestroyed units it names therefore have
                    // to survive (Hangor must survive -> Action_Victory=Taskforce2).
                    bool weLose = t._victory.enabled && t._victory.taskforce != null
                                 && t._victory.taskforce != Globals._playerTaskforce;
                    if (!weLose) continue;
                    try
                    {
                        foreach (var cD in t.Conditions)
                        {
                            Plugin.AirDiag("[Trig2] type=" + (cD != null ? cD._type.ToString() : "null")
                                + " units=" + (cD != null && cD._conditionUnits != null ? cD._conditionUnits.Count : -1));
                        }
                    }
                    catch { }
                    foreach (var c in t.Conditions)
                    {
                        if (c == null) continue;
                        // "X must survive" conditions name the hull that decides the
                        // mission. Put escorts on it instead of letting it sail alone.
                        if (c._type == Trigger.TriggerType.UnitDestroyed && c._conditionUnits != null)
                        {
                            foreach (var pu in c._conditionUnits)
                            {
                                if (pu == null || pu.IsDestroyed) continue;
                                // No side filter: the trigger action already says
                                // this hull must survive, and some scenarios park it
                                // in a neutral taskforce (Hangor in Encounter Off Diu).

                                // The named hull has to survive, which means it
                                // should not stand and fight. Send it away from
                                // the nearest threat instead of holding station.
                                Job priorJob;
                                bool hasJob = Jobs.TryGetValue(pu.UniqueID, out priorJob);
                                // A hull the mission says must survive may already have been
                                // handed a strike job. Evasion outranks it, otherwise the
                                // protection never lands (Hangor was tasked to attack first).
                                if (!hasJob || priorJob == null || priorJob.Kind != TaskKind.Evade)
                                {
                                    Assign(pu, new Job
                                    {
                                        Kind = TaskKind.Evade,
                                        Label = "规避（必须存活）",
                                        NextIssuedAt = 0,
                                        NextLogAt = 0,
                                        AirLogAt = 0,
                                    });
                                    Plugin.AirDiag("[Evade] " + pu.name + " 远离威胁（任务要求存活）");
                                }
                                foreach (var friend in NearbyFriends(pu, 40f))
                                {
                                    if (friend == null || friend.IsDestroyed) continue;
                                    if (friend.IsAirUnit) continue;
                                    // The protected hull must not be sent to escort
                                    // another protected hull - that just rotates them.
                                    if (c._conditionUnits.Contains(friend)) continue;
                                    if (Jobs.ContainsKey(friend.UniqueID)) continue;
                                    Assign(friend, new Job
                                    {
                                        Kind = TaskKind.Escort,
                                        SubjectUnitId = pu.UniqueID,
                                        Label = "护航 " + pu.name,
                                        NextIssuedAt = 0,
                                        NextLogAt = 0,
                                        AirLogAt = 0,
                                    });
                                    Plugin.AirDiag("[Escort] " + friend.name + " 护航 " + pu.name);
                                }
                            }
                            continue;
                        }
                        if (c._type != Trigger.TriggerType.UnitsInTheArea) continue;
                        if (!c._conditionPosition.enabled) continue;
                        if (c._conditionUnits == null) continue;
                        var pos = c._conditionPosition.position;
                        foreach (var u in c._conditionUnits)
                        {
                            if (u == null || u.IsDestroyed) continue;
                            // Neutral and enemy hulls do not take our orders: leaving them
                            // with a waypoint only wastes the escort that could screen them.
                            if (!u.IsPlayerObject) continue;
                            if (Jobs.TryGetValue(u.UniqueID, out var curJob) && curJob.Kind == TaskKind.Extract) continue;
                            Assign(u, new Job
                            {
                                Kind = TaskKind.Extract,
                                Center = pos,
                                Label = "撤往任务区域",
                                NextIssuedAt = 0,
                                NextLogAt = 0,
                                AirLogAt = 0,
                            });
                            Plugin.AirDiag("[Extract] 派发 " + u.name + " → 撤离区");
                            try { Plugin.Instance.Hud.Log("[Extract] " + u.name + " 撤往指定区域"); } catch { }
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.AirDiag("[Extract] 异常: " + e.GetType().Name + " " + e.Message); }
        }

        /// <summary>
        /// Mission conditions are nested: Condition_Condition1_Type is parsed into a child
        /// Trigger stored in _conditionTriggers while the parent stays Generic. Flatten
        /// the tree before looking for UnitsInTheArea.
        /// </summary>
        private static System.Collections.Generic.IEnumerable<Trigger> ExpandTriggers(
            System.Collections.Generic.List<Trigger> list)
        {
            if (list == null) yield break;
            foreach (var t in list)
            {
                if (t == null) continue;
                yield return t;
                if (t._conditionTriggers != null)
                    foreach (var sub in ExpandTriggers(t._conditionTriggers))
                        yield return sub;
            }
        }

        /// <summary>Friendly units of the same taskforce within maxKm.</summary>
        public static System.Collections.Generic.List<ObjectBase> NearbyFriends(ObjectBase centre, float maxKm)
        {
            var list = new System.Collections.Generic.List<ObjectBase>();
            try
            {
                if (centre == null) return list;
                var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
                if (om?._listOfAllUnits == null) return list;
                var here = centre._geoPosition;
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null || u == centre || u.IsDestroyed) continue;
                    if (u._taskforce != centre._taskforce) continue;
                    if (DistanceKm(here, u._geoPosition) <= maxKm) list.Add(u);
                }
            }
            catch { }
            return list;
        }

        public static ObjectBase FindNearestEnemyAir(ObjectBase unit, float maxKm)
        {
            if (unit == null) return null;
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            ObjectBase best = null;
            float bestDist = maxKm;
            var here = unit._geoPosition;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null || u == unit || u.IsDestroyed) continue;
                if (u._taskforce == unit._taskforce) continue;
                if (u._type != ObjectBase.ObjectType.Aircraft && u._type != ObjectBase.ObjectType.Helicopter) continue;
                float d = DistanceKm(here, u._geoPosition);
                if (d < bestDist) { bestDist = d; best = u; }
            }
            return best;
        }

        public static ObjectBase FindNearestEnemySub(ObjectBase unit, float maxKm)
        {
            if (unit == null) return null;
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            ObjectBase best = null;
            float bestDist = maxKm;
            var here = unit._geoPosition;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null || u == unit || u.IsDestroyed) continue;
                if (u._taskforce == unit._taskforce) continue;
                if (u._type != ObjectBase.ObjectType.Submarine) continue;
                float d = DistanceKm(here, u._geoPosition);
                if (d < bestDist) { bestDist = d; best = u; }
            }
            return best;
        }

        public static ObjectBase FindNearestFriend(ObjectBase unit, float maxKm)
        {
            if (unit == null) return null;
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            ObjectBase best = null;
            float bestDist = maxKm;
            var here = unit._geoPosition;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null || u == unit || u.IsDestroyed) continue;
                if (u._taskforce != unit._taskforce) continue;
                float d = DistanceKm(here, u._geoPosition);
                if (d < bestDist) { bestDist = d; best = u; }
            }
            return best;
        }

        /// <summary>Nearest enemy contact on our own plotting table (not the omniscient world list).</summary>
        /// <summary>Closest unit the mission names as a victory target.</summary>
        public static ObjectBase FindNearestObjectiveTarget(ObjectBase unit, float maxKm)
        {
            if (unit == null || ObjectiveTargets.Count == 0) return null;
            try
            {
                var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
                if (om?._listOfAllUnits == null) return null;
                ObjectBase best = null; float bestD = maxKm;
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null || u.IsDestroyed) continue;
                    if (!ObjectiveTargets.Contains(u.UniqueID)) continue;
                    if (u._taskforce == unit._taskforce) continue;
                    float d = DistanceKm(unit._geoPosition, u._geoPosition);
                    if (d < bestD) { bestD = d; best = u; }
                }
                return best;
            }
            catch { return null; }
        }

        public static ObjectBase FindNearestContact(ObjectBase unit, float maxKm)
        {
            if (unit == null) return null;
            var pt = Globals._playerTaskforce?.PlottingTable;
            var map = pt?.LocalVehicles;
            if (map != null)
            {
                ObjectBase best = null;
                float bestDist = maxKm;
                var here = unit._geoPosition;
                foreach (var kv in map)
                {
                    var ob = kv.Key;
                    if (ob == null || ob.IsDestroyed) continue;
                    if (ob._taskforce == null || ob._taskforce == unit._taskforce) continue;
                    // only hostile contacts are legitimate targets: fishing boats and
                    // other neutrals must never absorb an ASUW order
                    if (ob._taskforce.Side != Taskforce.TfType.Enemy) continue;
                    float d = DistanceKm(here, ob._geoPosition);
                    if (d < bestDist) { bestDist = d; best = ob; }
                }
                if (best != null) return best;
            }
            return FindNearestEnemyWorld(unit, maxKm);
        }

        private static ObjectBase FindNearestEnemyWorld(ObjectBase unit, float maxKm)
        {
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            ObjectBase best = null;
            float bestDist = maxKm;
            var here = unit._geoPosition;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null || u == unit || u.IsDestroyed) continue;
                if (u._taskforce == unit._taskforce) continue;
                if (u._taskforce.Side != Taskforce.TfType.Enemy) continue;
                float d = DistanceKm(here, u._geoPosition);
                if (d < bestDist) { bestDist = d; best = u; }
            }
            return best;
        }

        // ── tick ─────────────────────────────────────────────────────────────

        public static void Tick()
        {
            // Only the host (or a single-player game) runs delegated missions. A
            // connected guest asks the host to run them instead - see ApplyTask.
            if (Plugin.Instance != null && Plugin.Instance.Net.IsRunning && !Plugin.Instance.Net.IsHost) return;
            // The mission loader re-reads the ini and can reset this flag after our
            // plugin start, so keep it where the configuration says it should be.
            try
            {
                bool want = Plugin.Instance != null && Plugin.Instance.CfgAircraftAI != null && Plugin.Instance.CfgAircraftAI.Value;
                if (SeaPower.Globals.useExperimentalAircraftAI != want)
                {
                    SeaPower.Globals.useExperimentalAircraftAI = want;
                    Plugin.Log.LogInfo("[AI] 飞机 AI 状态机 → " + (want ? "启用" : "关闭"));
                }
            }
            catch { }

            if (Jobs.Count == 0) return;
            _tickAccum += UnityEngine.Time.unscaledDeltaTime;
            if (_tickAccum < 0.5f) return;
            _tickAccum = 0f;

            double now = GameTime.missionElapsedTime;
            if (now > _extractCheckAt)
            {
                _extractCheckAt = now + 30;
                TryAssignExtract();
                TryScanObjectives();
            }
            var dead = new List<int>();
            var damageSwitch = new List<(int id, TaskKind kind, float damage, string name)>();
            var supplyRun = new List<(int id, string name, string why)>();

            foreach (var job in Jobs.Values)
            {
                var unit = FindUnit(job.UnitId);
                if (unit == null || unit.IsDestroyed) { dead.Add(job.UnitId); continue; }

                AutoChaff(unit);

                if (unit.IsAirUnit && now > job.NextLogAt)
                {
                    job.NextLogAt = now + 20;
                    string subj = "none";
                    var sj = FindUnit(job.SubjectUnitId);
                    if (sj != null) subj = sj.name;
                    Plugin.Log.LogInfo("[Air] tick " + unit.name + " kind=" + job.Kind
                        + " subject=" + subj + " next=" + job.NextIssuedAt.ToString("0")
                        + " now=" + now.ToString("0"));
                }

                try
                {
                    if (now < job.NextIssuedAt) continue;
                    Run(unit, job, now, dead);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("[AI] " + job.Kind + " on " + unit.name + " failed: " + e.Message);
                    job.NextIssuedAt = now + 10;
                }
            }

            foreach (var id in dead) Jobs.Remove(id);

            foreach (var sw in damageSwitch)
            {
                Jobs[sw.id] = new Job
                {
                    UnitId = sw.id,
                    Kind = sw.kind,
                    Label = sw.kind == TaskKind.Rtb ? "损管返航" : "损管脱离",
                    StartedAt = now,
                };
                string text = "损管: " + sw.name + " 损伤 " + sw.damage.ToString("0") + "% → " + (sw.kind == TaskKind.Rtb ? "返航" : "脱离");
                Plugin.Log.LogWarning("[AI] " + text);
                try { Plugin.Instance.Hud.Log("[损管] " + text); } catch { }
            }
        }

        private static void Run(ObjectBase unit, Job job, double now, List<int> dead)
        {
            // Every mobile job runs at full ahead. The waypoint speed field is
            // advisory: the engine obeys the telegraph and forgets it between
            // waypoints, so re-assert it here. Station-keeping is excluded.
            if (!unit.IsAirUnit && job.Kind != TaskKind.Hold && job.Kind != TaskKind.None)
            {
                try { unit.setTelegraph(5); } catch { }
            }

            // Unity clamps a single frame to maximumDeltaTime (0.33 s by default),
            // which caps the effective time compression far below the requested 10x
            // once the frame time grows. Lift the ceiling so the scenario actually
            // advances at the requested rate.
            try
            {
                if (UnityEngine.Time.maximumDeltaTime < 5f) UnityEngine.Time.maximumDeltaTime = 5f;
            }
            catch { }

            // Submarines fight from depth. Left at periscope depth the enemy
            // helicopters and ASW aircraft see them immediately and they die
            // without ever launching. Preset 3 keeps them deep while still able
            // to fire; they surface only when the game decides to shoot.
            if (unit._type == ObjectBase.ObjectType.Submarine && unit is Submarine subUnit)
            {
                try { subUnit.setPresetDepth(3); } catch { }
            }

            switch (job.Kind)
            {
                case TaskKind.Patrol:
                case TaskKind.Recon:
                {
                    IssuePatrolPoint(unit, job);
                    job.NextIssuedAt = now + 150;
                    break;
                }
                case TaskKind.Blockade:
                {
                    // hold the line: alternate between two points on the arc
                    double angle = Rng.NextDouble() * Math.PI * 2;
                    var target = Offset(job.Center, Math.Cos(angle) * job.RadiusKm, Math.Sin(angle) * job.RadiusKm, 0);
                    IssueMove(unit, target);
                    job.NextIssuedAt = now + 90;
                    break;
                }
                case TaskKind.Screen:
                {
                    var guarded = FindUnit(job.SubjectUnitId);
                    if (guarded == null || guarded.IsDestroyed) { dead.Add(job.UnitId); break; }
                    // keep our own bearing from the guarded unit, at screen radius
                    double bearing = BearingDeg(guarded._geoPosition, unit._geoPosition);
                    var station = Offset(guarded._geoPosition, Math.Sin(bearing * Math.PI / 180) * job.RadiusKm,
                                                             Math.Cos(bearing * Math.PI / 180) * job.RadiusKm, 0);
                    IssueMove(unit, station);
                    job.NextIssuedAt = now + 12;
                    break;
                }
                case TaskKind.Picket:
                {
                    var guarded = FindUnit(job.SubjectUnitId);
                    if (guarded == null || guarded.IsDestroyed) { dead.Add(job.UnitId); break; }
                    double rad = job.BearingDeg * Math.PI / 180;
                    var station = Offset(guarded._geoPosition, Math.Sin(rad) * job.StandOffKm, Math.Cos(rad) * job.StandOffKm, 0);
                    IssueMove(unit, station);
                    job.NextIssuedAt = now + 15;
                    break;
                }
                case TaskKind.Escort:
                {
                    var subject = FindUnit(job.SubjectUnitId);
                    if (subject == null || subject.IsDestroyed) { dead.Add(job.UnitId); break; }
                    var a = unit._geoPosition;
                    var b = subject._geoPosition;
                    float dist = DistanceKm(a, b);
                    job.LastDistanceKm = dist;
                    if (dist > 4f) { IssueMove(unit, b); job.NextIssuedAt = now + 5; }
                    else job.NextIssuedAt = now + 4;
                    break;
                }
                case TaskKind.Shadow:
                {
                    var contact = FindUnit(job.SubjectUnitId);
                    if (contact == null || contact.IsDestroyed) { dead.Add(job.UnitId); break; }
                    float d = DistanceKm(unit._geoPosition, contact._geoPosition);
                    job.LastDistanceKm = d;
                    if (d > job.StandOffKm * 1.4f) { IssueMove(unit, contact._geoPosition); job.NextIssuedAt = now + 6; }
                    else if (d < job.StandOffKm * 0.6f) { IssueMove(unit, Offset(unit._geoPosition, 0, -job.StandOffKm * 0.5f, 0)); job.NextIssuedAt = now + 10; }
                    else job.NextIssuedAt = now + 6;
                    break;
                }
                case TaskKind.Intercept:
                {
                    var target = FindUnit(job.SubjectUnitId);
                    if (target == null || target.IsDestroyed) { dead.Add(job.UnitId); break; }
                    IssueMove(unit, target._geoPosition);
                    job.NextIssuedAt = now + 8;
                    break;
                }
                case TaskKind.StrikeSurface:
                case TaskKind.StrikeLand:
                {
                    // The game only drives MoveToEngage for missiles against air
                    // targets (EngageTaskBeyondShotRange returns false for everything
                    // else), so an aircraft tasked with ASUW never closes the range on
                    // its own. Drive the approach here until the weapon can actually
                    // bear, then let the game run the attack cycle.
                    if (unit.IsAirUnit)
                    {
                        var tgt0 = FindUnit(job.SubjectUnitId);
                        if (tgt0 != null && !tgt0.IsDestroyed)
                        {
                            float km = DistanceKm(unit._geoPosition, tgt0._geoPosition);
                            // Cannon only bears at 1-2 km, so at night (when bombs
                            // and rockets cannot be aimed at all) the aircraft has to get
                            // right on top of the target.
                            float approachKm = CannotStrikeAtNight() ? 1.5f : 4f;
                            if (km > approachKm)
                            {
                                IssueMove(unit, tgt0._geoPosition, WaypointData.WaypointHeightState.VeryLow);
                                job.NextIssuedAt = now + 15;
                                if (now > job.AirLogAt)
                                {
                                    job.AirLogAt = now + 120;
                                    float altA = 0f;
                                    try { altA = (float)unit._geoPosition._height; } catch { }
                                    Plugin.AirDiag("[Air] " + unit.name + " 接近目标 " + km.ToString("F1")
                                        + "km 高度 " + (altA * 1000f).ToString("0") + "m");
                                }
                                break;
                            }
                        }
                    }


                    // Air-to-surface cycle control. Without this the aircraft keeps the
                    // same EngageTask forever: it drops its bombs, the task stays queued,
                    // and it circles the target with nothing left to release. Break off
                    // after a release, and go home when the racks are empty.
                    if (unit.IsAirUnit)
                    {
                        int ammoNow = UnitCapability.AmmoLeft(unit);
                        if (ammoNow <= 0)
                        {
                            job.Kind = TaskKind.Rtb;
                            job.Status = "弹药耗尽返航";
                            job.EngagedTargetId = 0;
                            job.NextIssuedAt = now + 30;
                            Plugin.AirDiag("[AI] " + unit.name + " 弹药耗尽 → 返航");
                            try { Plugin.Instance.Hud.Log("[AI] " + unit.name + " 弹药耗尽返航"); } catch { }
                            break;
                        }
                        if (job.LastAmmo > 0 && ammoNow < job.LastAmmo)
                        {
                            job.LastAmmo = ammoNow;   // record before leaving so re-entry does not re-trigger
                            job.Kind = TaskKind.Evade;
                            job.Status = "投弹脱离";
                            job.EngagedTargetId = 0;
                            job.NextIssuedAt = now + 25;
                            Plugin.AirDiag("[AI] " + unit.name + " 投弹完成 → 脱离 (" + ammoNow + ")");
                            try { Plugin.Instance.Hud.Log("[AI] " + unit.name + " 投弹脱离"); } catch { }
                            break;
                        }
                        job.LastAmmo = ammoNow;
                    }

                    var target = FindUnit(job.SubjectUnitId);
                    if (target == null || target.IsDestroyed)
                    {
                        // The assigned target is gone. Pick another contact instead of
                        // re-issuing a sweep at a dead unit id - that loop kept aircraft
                        // orbiting empty water for the rest of the mission.
                        var next = FindNearestContact(unit, 250f);
                        if (next != null && next.UniqueID != job.SubjectUnitId)
                        {
                            job.SubjectUnitId = next.UniqueID;
                            job.EngagedTargetId = 0;
                            job.NextIssuedAt = now + 5;
                            Plugin.Log.LogInfo("[AI] " + unit.name + " 目标失效，改打 " + next.name);
                            try { Plugin.Instance.Hud.Log("[AI] " + unit.name + " 改打 " + next.name); } catch { }
                            break;
                        }

                        // nothing left to attack: go home rather than circle
                        job.Kind = TaskKind.Rtb;
                        job.Status = "无目标返航";
                        job.EngagedTargetId = 0;
                        job.NextIssuedAt = now + 30;
                        Plugin.Log.LogInfo("[AI] " + unit.name + " 无目标可打 → 返航");
                        try { Plugin.Instance.Hud.Log("[AI] " + unit.name + " 无目标返航"); } catch { }
                        break;
                    }
                    // The game already owns the attack cycle: an EngageTask beyond
                    // weapon range makes Aircraft.HasMoveToEngageTask() true, which
                    // drives moveToEngage -> Aligning -> engageSurfaceContact
                    // (dive/toss bombing) -> state_default, and Winchester brings it
                    // home when the racks are empty. So the mod only has to put the
                    // target into the engage queue - at ANY range. Gating this on a
                    // hand-rolled 18 km threshold was why aircraft never pressed home:
                    // they flew near the enemy and circled.
                    TryEngage(unit, target);

                    if (unit.IsAirUnit && now > job.AirLogAt)
                    {
                        job.AirLogAt = now + 120;
                        float d = DistanceKm(unit._geoPosition, target._geoPosition);
                        float alt = 0f;
                        try { alt = (float)unit._geoPosition._height; } catch { }
                        Plugin.AirDiag("[Air] " + unit.name + " 交战任务已下 距目标 "
                            + d.ToString("0.0") + "km 高度 " + (alt * 1000f).ToString("0")
                            + "m 弹药 " + UnitCapability.AmmoLeft(unit) + " 目标 " + target.name + " 夜间=" + (CannotStrikeAtNight() ? 1 : 0));
                    }

                    // Altitude is the other half of the problem: TryEngage alone leaves
                    // the aircraft at cruise altitude (~13500 m), where its cannon cannot
                    // reach a ship 15 km away. Vector it down once per target; the game
                    // state machine then flies the dive. Re-issuing every tick would keep
                    // clearing the run-in.
                    if (unit.IsAirUnit && job.EngagedTargetId != target.UniqueID)
                    {
                        IssueMove(unit, target._geoPosition, WaypointData.WaypointHeightState.VeryLow);
                        job.NextIssuedAt = now + 45;
                    }
                    else
                    {
                        job.NextIssuedAt = now + 15;
                    }

                    job.EngagedTargetId = target.UniqueID;
                    break;
                }
                case TaskKind.AaPatrol:
                {
                    // AAW was declared in the enum but never implemented: units given a
                    // CAP station simply did nothing when hostile aircraft appeared. Hunt
                    // the nearest air contact with the ship's SAMs / the fighter's AAMs,
                    // otherwise hold station over the force.
                    var foe = FindNearestEnemyAir(unit, 80f);
                    if (foe != null)
                    {
                        TryEngage(unit, foe);
                        job.EngagedTargetId = foe.UniqueID;
                        job.NextIssuedAt = now + 15;
                        if (now > job.AirLogAt)
                        {
                            job.AirLogAt = now + 120;
                            Plugin.AirDiag("[AA] " + unit.name + " 交战空中目标 " + foe.name
                                + " 距离 " + DistanceKm(unit._geoPosition, foe._geoPosition).ToString("F1") + "km");
                        }
                        break;
                    }

                    IssueMove(unit, job.Center);
                    job.NextIssuedAt = now + 60;
                    break;
                }

                case TaskKind.AswPatrol:
                case TaskKind.AswBarrier:
                {
                    // ASW is a hunt, not a station-keeping exercise. The old code
                    // only flew between two points on the barrier line, so a submarine
                    // could sit under the task force untouched. Engage any hostile sub
                    // in range first; only fall back to the patrol pattern when the
                    // water is empty.
                    var sub = FindNearestEnemySub(unit, 60f);
                    if (sub != null)
                    {
                        TryEngage(unit, sub);
                        job.EngagedTargetId = sub.UniqueID;
                        job.NextIssuedAt = now + 20;
                        if (now > job.AirLogAt)
                        {
                            job.AirLogAt = now + 120;
                            Plugin.AirDiag("[ASW] " + unit.name + " 猎杀潜艇 " + sub.name
                                + " 距离 " + DistanceKm(unit._geoPosition, sub._geoPosition).ToString("F1") + "km");
                        }
                        break;
                    }

                    if (job.Kind == TaskKind.AswPatrol)
                    {
                        // sweep the patrol circle
                        var here = unit._geoPosition;
                        var centre = job.Center;
                        double ang = (Rng.Next(360)) * Math.PI / 180.0;
                        var leg = Offset(centre,
                            Math.Sin(ang) * Math.Max(10f, job.RadiusKm),
                            Math.Cos(ang) * Math.Max(10f, job.RadiusKm), 0);
                        IssueMove(unit, leg);
                        job.NextIssuedAt = now + 90;
                        break;
                    }

                    // alternate ends of a line laid across the barrier bearing
                    bool north = Rng.Next(2) == 0;
                    double rad = job.LineBearingDeg * Math.PI / 180.0;
                    double half = job.LineLengthKm / 2.0;
                    double east = Math.Sin(rad) * half * (north ? 1 : -1);
                    double northKm = Math.Cos(rad) * half * (north ? 1 : -1);
                    IssueMove(unit, Offset(job.Center, east, northKm, 0));
                    job.NextIssuedAt = now + 120;
                    break;
                }
                case TaskKind.Evade:
                {
                    var threat = FindNearestEnemyWorld(unit, 100f);
                    // A strike aircraft that broke off after a release re-enters the
                    // attack while it still has stores; otherwise it would fly home after
                    // one bomb run.
                    if (unit.IsAirUnit && job.LastAmmo > 0 && UnitCapability.AmmoLeft(unit) > 0)
                    {
                        job.Kind = TaskKind.StrikeSurface;
                        job.EngagedTargetId = 0;
                        job.NextIssuedAt = now + 5;
                        Plugin.AirDiag("[AI] " + unit.name + " 脱离完成 → 再次进入攻击");
                        break;
                    }

                    // No threat in range any more: a hull the mission wants alive can go
                    // back on the offensive. Without this it evades forever and the
                    // scenario stalls to the timeout (Denmark Strait ran 9 min vs 2 min).
                    if (threat == null)
                    {
                        job.Kind = TaskKind.StrikeSurface;
                        job.EngagedTargetId = 0;
                        job.NextIssuedAt = now + 5;
                        break;
                    }
                    double away = BearingDeg(threat._geoPosition, unit._geoPosition);
                    var escape = Offset(unit._geoPosition, Math.Sin(away * Math.PI / 180) * 40,
                                                         Math.Cos(away * Math.PI / 180) * 40, 0);
                    IssueMove(unit, escape);
                    job.NextIssuedAt = now + 25;
                    break;
                }
                case TaskKind.Extract:
                {
                    // The formation keeps re-adopting the hull; force independence every
                    // check or it drifts with the formation centre instead of leaving.
                    try
                    {
                        // FollowingFormation reads FormationStation.UnitActsIndependently,
                        // not ObjectBase.ActsIndependentlyInFormation - that flag alone
                        // does nothing while the station still holds the hull.
                        var stationX = unit.Formation?.GetStationForUnit(unit);
                        if (stationX != null) stationX.UnitActsIndependently.Value = true;
                        // The station flag alone still leaves the hull tied to the
                        // formation's speed limit; drop the formation reference so the
                        // engine telegraph is the only thing governing its speed.
                        try { unit.Formation = null; } catch { }
                        unit.ActsIndependentlyInFormation.Value = true;
                    }
                    catch { }
                    // RemoveWaypoints + setWaypointTask resets the helm; calling it
                    // every half minute kept the ship at ~1 knot. Only correct when
                    // it has actually drifted off, and then rarely.
                    float kmE = DistanceKm(unit._geoPosition, job.Center);
                    if (now >= job.NextIssuedAt)
                    {
                        job.Wpt = IssueMove(unit, job.Center);
                        job.NextIssuedAt = now + 300;
                    }
                    // The telegraph set with a waypoint is a one-shot: the game reverts to
                    // the default belay once the task settles, so re-apply it every check.
                    try
                    {
                        // Re-assert the engine telegraph too: the waypoint speed field
                        // alone does not survive the game recalculating the helm.
                        try { if (!unit.IsAirUnit) unit.setTelegraph(5); } catch { }
                        var w = job.Wpt;
                        if (w != null)
                        {
                            const System.Reflection.BindingFlags BF = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                            var tw = w.GetType();
                            tw.GetField("_setSpeed", BF)?.SetValue(w, true);
                            var pw = tw.GetField("_speedState", BF)?.GetValue(w);
                            pw?.GetType().GetProperty("value")?.SetValue(pw, SeapowerUI.ViewModels.ObjectSpeed.SpeedSettings.Ahead_Full);
                        }
                    }
                    catch { }
                    if (now > job.AirLogAt && Math.Abs(unit._velocityInKnots) > 0.5f)
                    {
                        job.AirLogAt = now + 120;
                        Plugin.AirDiag("[Extract] " + unit.name + " 撤往指定区域 距离 "
                            + kmE.ToString("F1") + "km 编队=" + (unit.FollowingFormation ? "Y" : "N")
                            + " 档位=" + unit.getTelegraph() + " 实速=" + unit._velocityInKnots.ToString("F1") + "节"
                            + " 现在=" + unit._geoPosition._latitude.ToString("F3") + "," + unit._geoPosition._longitude.ToString("F3")
                            + " 目标=" + job.Center._latitude.ToString("F3") + "," + job.Center._longitude.ToString("F3"));
                    }
                    break;
                }
                case TaskKind.Hold:
                {
                    IssueMove(unit, job.Center);
                    job.NextIssuedAt = now + 120;
                    break;
                }
                case TaskKind.Rtb:
                {
                    var home = unit.getHomeBase();
                    if (home != null) IssueMove(unit, home._geoPosition);
                    job.NextIssuedAt = now + 60;
                    break;
                }
                case TaskKind.Rally:
                {
                    // close up on the rest of the force: average own-unit position,
                    // skipping the unit itself so it does not orbit its own stern
                    var centre = FleetCentre(unit);
                    if (centre.HasValue) IssueMove(unit, centre.Value);
                    job.NextIssuedAt = now + 20;
                    break;
                }
            }
        }

        private static void IssuePatrolPoint(ObjectBase unit, Job job)
        {
            // Walk the perimeter in order rather than jumping at random: a patrol
            // should read as a deliberate sweep on the plot, not a scribble.
            job.PatrolStep++;
            double angle = job.PatrolStep * (Math.PI * 2.0 / 6.0);
            double r = job.RadiusKm * (0.75 + 0.25 * Rng.NextDouble());
            var target = Offset(job.Center, Math.Cos(angle) * r, Math.Sin(angle) * r, 0);
            IssueMove(unit, target);
            Plugin.Log.LogInfo("[AI] " + unit.name + " leg " + job.PatrolStep + " -> " + target._latitude.ToString("F3") + "," + target._longitude.ToString("F3"));
        }

        private static object IssueMove(ObjectBase unit, GeoPosition target, WaypointData.WaypointHeightState? altitude = null)
        {
            try
            {
                bool prev = Sim.CommandApplier.ApplyingFromNetwork;
                Sim.CommandApplier.ApplyingFromNetwork = true;
                try
                {
                    // Airframes must never get a Number waypoint: that is the target's
                    // own height, which for a ship contact is sea level. They fly high
                    // unless an attack run explicitly asks for low level.
                    var state = altitude ?? (unit.IsAirUnit
                        ? WaypointData.WaypointHeightState.VeryLow
                        : WaypointData.WaypointHeightState.Number);
                    unit.RemoveWaypoints();
                    // setWaypointTask(geoPos, name, heightState) carries no speed, so the
                    // ship falls back to its default belay. Set the engine telegraph the
                    // same way the player UI does when picking "ahead full".
                    var wpTask = unit.setWaypointTask(target, null, state);
                    try
                    {
                        wpTask._setSpeed = true;
                        wpTask._speedState.value = SeapowerUI.ViewModels.ObjectSpeed.SpeedSettings.Ahead_Full;
                    }
                    catch { }

                    // The waypoint speed is only advisory; the engine obeys the telegraph.
                    // 5 is full ahead (getSpeedForTelegraph divides the telegraph by five)
                    // and this is what the game itself issues to force a sprint.
                    try
                    {
                        if (!unit.IsAirUnit) unit.setTelegraph(5);
                    }
                    catch { }
                    return wpTask;
                }
                finally { Sim.CommandApplier.ApplyingFromNetwork = prev; }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[AI] move failed: " + e.Message);
                return null;
            }
        }

        // ── geo helpers ──────────────────────────────────────────────────────

        public static GeoPosition Offset(GeoPosition p, double eastKm, double northKm, double heightKm)
        {
            double lat = p._latitude + northKm / 111.32;
            double cos = Math.Cos(p._latitude * Math.PI / 180.0);
            double lon = p._longitude + (Math.Abs(cos) < 1e-6 ? 0 : eastKm / (111.32 * cos));
            return new GeoPosition(lat, lon, p._height + heightKm);
        }

        public static float DistanceKm(GeoPosition a, GeoPosition b)
        {
            double dLat = (b._latitude - a._latitude) * 111.32;
            double cos = Math.Cos(a._latitude * Math.PI / 180.0);
            double dLon = (b._longitude - a._longitude) * 111.32 * (Math.Abs(cos) < 1e-6 ? 1 : cos);
            return (float)Math.Sqrt(dLat * dLat + dLon * dLon);
        }

        /// <summary>Compass bearing from a to b, degrees clockwise from north.</summary>
        public static double BearingDeg(GeoPosition a, GeoPosition b)
        {
            double dLat = (b._latitude - a._latitude) * 111.32;
            double cos = Math.Cos(a._latitude * Math.PI / 180.0);
            double dLon = (b._longitude - a._longitude) * 111.32 * (Math.Abs(cos) < 1e-6 ? 1 : cos);
            double deg = Math.Atan2(dLon, dLat) * 180.0 / Math.PI;
            return (deg + 360.0) % 360.0;
        }

        /// <summary>
        /// Linear scan of the live unit list. The id dictionary is private and its
        /// key semantics are not documented, so the list is the honest source: it
        /// is the same collection the game iterates, and a few dozen units at two
        /// lookups a second costs nothing.
        /// </summary>
        private static ObjectBase FindUnit(int id)
        {
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            foreach (var u in om._listOfAllUnits)
                if (u != null && u.UniqueID == id) return u;
            return null;
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<ObjectsManager, Dictionary<int, ObjectBase>> ObjectsById =
            HarmonyLib.AccessTools.FieldRefAccess<ObjectsManager, Dictionary<int, ObjectBase>>("_objectsDictionary");
    }
}