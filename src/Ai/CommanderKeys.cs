using System.Collections.Generic;
using SeaPower;
using SeaPowerTogether.Sim;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Selected-unit helpers shared by the panel buttons and the hotkeys. Every
    /// action resolves its own subject (nearest friendly ship, nearest contact on
    /// the plotting table) so a single key press is enough during a fight.
    ///
    /// One submission path for all of them: a single-player or hosting game runs
    /// the mission locally, a connected guest forwards it to the host so both
    /// machines cannot end up running different copies of the same job.
    /// </summary>
    public static class CommanderKeys
    {
        /// <summary>Scope every order is issued over: one ship, its formation, or the whole taskforce.</summary>
        public static AiCommander.Scope Scope = AiCommander.Scope.Single;

        public static ObjectBase Selected()
        {
            try
            {
                if (!Singleton<RenderPosition>.InstanceExists(false)) return null;
                return Singleton<RenderPosition>.Instance.SelectedObject;
            }
            catch { return null; }
        }

        public static void Execute(TaskKind kind)
        {
            switch (kind)
            {
                case TaskKind.Patrol: PatrolSelected(); break;
                case TaskKind.AswPatrol: AswPatrol(); break;
                case TaskKind.AswBarrier: AswBarrier(); break;
                case TaskKind.AaPatrol: AaPatrol(); break;
                case TaskKind.Screen: ScreenSelected(); break;
                case TaskKind.Picket: PicketSelected(); break;
                case TaskKind.Escort: EscortSelected(); break;
                case TaskKind.Blockade: BlockadeSelected(); break;
                case TaskKind.Recon: ReconSelected(); break;
                case TaskKind.Shadow: ShadowSelected(); break;
                case TaskKind.StrikeSurface: StrikeSurfaceSelected(); break;
                case TaskKind.StrikeLand: StrikeLandSelected(); break;
                case TaskKind.Intercept: InterceptSelected(); break;
                case TaskKind.Rally: RallySelected(); break;
                case TaskKind.Hold: HoldSelected(); break;
                case TaskKind.Evade: EvadeSelected(); break;
                case TaskKind.Rtb: RtbSelected(); break;
            }
        }

        public static void PatrolSelected() => WithSelected(u => Submit(TaskKind.Patrol, u, null, u._geoPosition, 10f));
        public static void PatrolWide() => WithSelected(u => Submit(TaskKind.Patrol, u, null, u._geoPosition, 30f));
        public static void ReconSelected() => WithSelected(u => Submit(TaskKind.Recon, u, null, u._geoPosition, 40f));
        public static void ClearSelected() => WithSelected(u => Submit(TaskKind.None, u, null, u._geoPosition));
        public static void RtbSelected() => WithSelected(u => Submit(TaskKind.Rtb, u, null, u._geoPosition));
        public static void RallySelected() => WithSelected(u => Submit(TaskKind.Rally, u, null, u._geoPosition));
        public static void HoldSelected() => WithSelected(u => Submit(TaskKind.Hold, u, null, u._geoPosition));
        public static void EvadeSelected() => WithSelected(u => Submit(TaskKind.Evade, u, null, u._geoPosition));
        public static void BlockadeSelected() => WithSelected(u => Submit(TaskKind.Blockade, u, null, u._geoPosition, 20f));
        public static void AswPatrol() => WithSelected(u => Submit(TaskKind.AswPatrol, u, null, u._geoPosition, 15f));
        public static void AswBarrier() => WithSelected(u => Submit(TaskKind.AswBarrier, u, null, u._geoPosition, 30f));
        public static void AaPatrol() => WithSelected(u => Submit(TaskKind.AaPatrol, u, null, u._geoPosition, 20f));

        public static void EscortSelected()
        {
            WithSelected(u =>
            {
                var friend = AiCommander.FindNearestFriend(u, 10f);
                if (friend != null) Submit(TaskKind.Escort, u, friend, friend._geoPosition, 0f, 3f);
                else Plugin.Log.LogWarning("[AI] no friendly unit within 10km to escort");
            });
        }

        public static void ScreenSelected()
        {
            WithSelected(u =>
            {
                var friend = AiCommander.FindNearestFriend(u, 15f);
                if (friend != null) Submit(TaskKind.Screen, u, friend, friend._geoPosition, 8f);
                else Plugin.Log.LogWarning("[AI] no friendly unit within 15km to screen");
            });
        }

        public static void PicketSelected()
        {
            WithSelected(u =>
            {
                var friend = AiCommander.FindNearestFriend(u, 30f);
                if (friend != null) Submit(TaskKind.Picket, u, friend, friend._geoPosition, 0f, 35f, 0f);
                else Plugin.Log.LogWarning("[AI] no friendly unit within 30km for a picket station");
            });
        }

        public static void ShadowSelected()
        {
            WithSelected(u =>
            {
                var contact = AiCommander.FindNearestContact(u, 120f);
                if (contact != null) Submit(TaskKind.Shadow, u, contact, contact._geoPosition, 0f, 20f);
                else Plugin.Log.LogWarning("[AI] no contact on the plot to shadow");
            });
        }

        public static void InterceptSelected()
        {
            WithSelected(u =>
            {
                var contact = AiCommander.FindNearestContact(u, 150f);
                if (contact != null) Submit(TaskKind.Intercept, u, contact, contact._geoPosition, 0f, 40f);
                else Plugin.Log.LogWarning("[AI] no contact to intercept");
            });
        }

        public static void StrikeSurfaceSelected()
        {
            WithSelected(u =>
            {
                var contact = AiCommander.FindNearestContact(u, 200f);
                if (contact != null) Submit(TaskKind.StrikeSurface, u, contact, contact._geoPosition);
                else Plugin.Log.LogWarning("[AI] no surface contact to strike");
            });
        }

        public static void StrikeLandSelected()
        {
            WithSelected(u =>
            {
                var contact = AiCommander.FindNearestContact(u, 200f);
                if (contact != null) Submit(TaskKind.StrikeLand, u, contact, contact._geoPosition);
                else Plugin.Log.LogWarning("[AI] no target to strike");
            });
        }

        /// <summary>
        /// Public so the panel can name a station explicitly instead of inheriting
        /// one. Applies to every suitable unit inside the requested scope, which is
        /// what keeps a formation order from becoming six separate clicks.
        /// </summary>
        public static void SubmitAt(TaskKind kind, ObjectBase unit, ObjectBase subject, GeoPosition center,
            float radius = 0f, float standOff = 0f, float bearing = 0f,
            AiCommander.Scope scope = AiCommander.Scope.Single)
        {
            if (unit == null) return;
            var units = AiCommander.UnitsInScope(scope, unit);
            int issued = 0;
            foreach (var u in units)
            {
                if (!AiCommander.IsSuitable(kind, u)) continue;
                SubmitOne(kind, u, subject, center, radius, standOff, bearing);
                issued++;
            }
            if (issued == 0) Plugin.Log.LogInfo("[AI] no unit in scope can take " + kind);
        }

        private static void SubmitOne(TaskKind kind, ObjectBase unit, ObjectBase subject, GeoPosition center,
            float radius, float standOff, float bearing)
        {
            var net = Plugin.Instance.Net;
            if (net.IsRunning && !net.IsHost)
            {
                CommandApplier.SendAiTask(kind, unit, subject, center, radius, standOff, bearing);
            }
            else
            {
                AiCommander.ApplyTask(kind, unit, subject, center, radius, standOff, bearing);
            }
        }

        private static void Submit(TaskKind kind, ObjectBase unit, ObjectBase subject, GeoPosition center,
            float radius = 0f, float standOff = 0f, float bearing = 0f)
            => SubmitAt(kind, unit, subject, center, radius, standOff, bearing, Scope);

        /// <summary>True when the mission wants a point on the chart rather than the unit's own position.</summary>
        public static bool NeedsStation(TaskKind kind)
        {
            switch (kind)
            {
                case TaskKind.Patrol:
                case TaskKind.AswPatrol:
                case TaskKind.AswBarrier:
                case TaskKind.AaPatrol:
                case TaskKind.Blockade:
                case TaskKind.Recon:
                    return true;
                default:
                    return false;
            }
        }


        /// <summary>
        /// Fleet-wide deployment for one task kind. Rally is special-cased to only
        /// pull in units that are actually out of station, otherwise "form up" would
        /// tear every ship away from whatever it is doing.
        /// </summary>
        public static int DeployFor(TaskKind kind) => DeployFor(kind, null);

        /// <summary>
        /// Fleet-wide (or group-wide) deployment. Ships in a formation are ordered
        /// through their leader only and the formation is put into follow-the-leader,
        /// so a group manoeuvres as one body instead of every hull steering its own
        /// intercept. Hurt hulls are skipped except for damage-control orders.
        /// </summary>
        public static int DeployFor(TaskKind kind, TaskGroups.Group group)
        {
            var units = new List<ObjectBase>();
            if (group != null)
            {
                units.AddRange(TaskGroups.Resolve(group));
            }
            else
            {
                var tf = Globals._playerTaskforce;
                if (tf?.TaskforceObjects == null) return 0;
                foreach (var u in tf.TaskforceObjects)
                    if (u != null && !u.IsDestroyed) units.Add(u);
            }
            if (units.Count == 0) return 0;

            if (kind == TaskKind.Rally)
            {
                var centre = AiCommander.FleetCentre(null);
                if (!centre.HasValue) return 0;
                var far = new List<ObjectBase>();
                foreach (var u in units)
                    if (AiCommander.DistanceKm(u._geoPosition, centre.Value) > 25f) far.Add(u);
                if (far.Count == 0) return 0;
                units = far;
            }

            ObjectBase subject = null;
            if (kind == TaskKind.StrikeSurface || kind == TaskKind.Intercept || kind == TaskKind.StrikeLand)
                subject = AiCommander.FindNearestObjectiveTarget(units[0], 300f) ?? AiCommander.FindNearestContact(units[0], 300f);

            int n = 0;
            var issued = new HashSet<int>();
            foreach (var u in units)
            {
                if (!AiCommander.IsSuitable(kind, u)) continue;
                if (kind != TaskKind.Evade && kind != TaskKind.Rtb && u._overallDamage >= 35f) continue;

                var leader = AiCommander.ResolveLeader(u) ?? u;
                if (!issued.Add(leader.UniqueID)) continue;

                try
                {
                    if (leader.Formation != null && kind != TaskKind.Evade && kind != TaskKind.Rtb)
                        leader.Formation.SelectedControlMode = UnitFormation.ControlMode.FollowLeader;
                }
                catch { }

                // Recon has to cover ground: 15 km barely reaches the horizon, so a
                // force with no contact searched a circle it had already cleared and
                // sat there for half an hour. Aircraft sweep a much wider box.
                float deployRadius = kind == TaskKind.Recon ? 150f
                                  : (kind == TaskKind.AswPatrol || kind == TaskKind.AswBarrier) ? 80f
                                  : 15f;
                SubmitAt(kind, leader, subject, leader._geoPosition, deployRadius, 0f, 0f);
                n++;
            }

            if (n > 0)
            {
                string where = group != null ? group.Name : "全队";
                Plugin.Log.LogInfo("[Deploy] " + kind + " → " + where + " " + n + " 个编队");
                try { Plugin.Instance.Hud.Log("[部署] " + kind + " → " + where + " " + n + " 个编队"); } catch { }
            }
            return n;
        }
        /// </summary>
        public static void SetWeaponAll(ObjectBase.WeaponStatus status)
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return;
            int n = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                try { u.SetWeaponStatus(status, false); n++; } catch { }
            }
            if (n > 0) Plugin.Log.LogInfo("[Weapon] " + status + " → " + n + " 艘");
        }


        /// <summary>
        /// Sensors on/off for the whole force. Applied on every phase change: a force
        /// that manoeuvres and fights with its radars dark is blind, and the earlier
        /// builds did exactly that because sensors were only enabled per task.
        /// </summary>
        public static void SetSensorsAll(bool on)
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return;
            int n = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                UnitCapability.SensorsOn(u, on);
                n++;
            }
            if (n > 0) Plugin.Log.LogInfo("[Sensors] " + (on ? "on" : "off") + " → " + n + " 艘");
        }


        /// <summary>Set the radiation level for the whole force.</summary>
        public static void SetEmconAll(UnitCapability.Emcon level)
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return;
            int n = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                UnitCapability.SetEmcon(u, level);
                n++;
            }
            if (n > 0) Plugin.Log.LogInfo("[EMCON] " + level + " → " + n + " 艘");
        }

        /// <summary>Single-hull deployment, used by damage-control advice.</summary>
        public static int DeployOne(TaskKind kind, ObjectBase unit)
        {
            if (unit == null || unit.IsDestroyed) return 0;
            if (!AiCommander.IsSuitable(kind, unit)) return 0;
            var leader = AiCommander.ResolveLeader(unit) ?? unit;
            SubmitAt(kind, leader, null, leader._geoPosition, 15f, 0f, 0f);
            try { Plugin.Instance.Hud.Log("[单舰] " + kind + " → " + unit.name); } catch { }
            return 1;
        }

        private static void WithSelected(System.Action<ObjectBase> action)
        {
            var u = Selected();
            if (u == null)
            {
                Plugin.Log.LogInfo("[AI] no unit selected");
                return;
            }
            action(u);
        }
    }
}