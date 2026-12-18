using System;
using HarmonyLib;
using LiteNetLib.Utils;
using SeaPower;
using SeaPowerTogether.Net;
using UnityEngine;

namespace SeaPowerTogether.Sim
{
    /// <summary>
    /// Guest orders travel upstream and are re-issued on the host exactly as the
    /// guest's own click would have issued them there. The host never trusts the
    /// guest with a unit id it does not own; ownership is checked by the session
    /// policy (co-op: shared side; PvP: side must match the sender's side).
    /// </summary>
    public static class CommandApplier
    {
        public static bool ApplyingFromNetwork;

        // ── guest side: send ─────────────────────────────────────────────────

        public static void SendMove(ObjectBase unit, GeoPosition target)
        {
            if (unit == null) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.Command);
            w.Put((byte)CommandKind.MoveTo);
            w.Put(unit.UniqueID);
            w.Put(target._latitude);
            w.Put(target._longitude);
            w.Put(target._height);
            Plugin.Instance.Net.SendToServer(w.CopyData());
        }

        public static void SendAttack(ObjectBase unit, ObjectBase target, string ammoId, int shots)
        {
            if (unit == null) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.Command);
            w.Put((byte)CommandKind.AttackUnit);
            w.Put(unit.UniqueID);
            w.Put(target.UniqueID);
            w.Put(ammoId ?? "");
            w.Put((byte)Mathf.Clamp(shots, 0, 255));
            Plugin.Instance.Net.SendToServer(w.CopyData());
        }

        public static void SendSpeed(ObjectBase unit, int telegraph)
        {
            if (unit == null) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.Command);
            w.Put((byte)CommandKind.SetSpeed);
            w.Put(unit.UniqueID);
            w.Put(telegraph);
            Plugin.Instance.Net.SendToServer(w.CopyData());
        }

        /// <summary>Guest asks the host to run a delegated mission on one of our units.</summary>
        public static void SendAiTask(Ai.TaskKind task, ObjectBase unit, ObjectBase subject,
            GeoPosition center, float radius, float standOff, float bearing)
        {
            if (unit == null) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.Command);
            w.Put((byte)CommandKind.AiTask);
            w.Put(unit.UniqueID);
            w.Put((byte)task);
            w.Put(subject != null ? subject.UniqueID : 0);
            w.Put(center._latitude);
            w.Put(center._longitude);
            w.Put(center._height);
            w.Put(radius);
            w.Put(standOff);
            w.Put(bearing);
            Plugin.Instance.Net.SendToServer(w.CopyData());
        }

        // ── host side: apply ─────────────────────────────────────────────────

        public static void ApplyOnHost(NetDataReader r)
        {
            if (!Plugin.Instance.Net.IsHost) return;
            var kind = (CommandKind)r.GetByte();
            int unitId = r.GetInt();

            var unit = FindUnit(unitId);
            if (unit == null)
            {
                Plugin.Log.LogWarning("[Cmd] unknown unit " + unitId + " for " + kind);
                return;
            }

            ApplyingFromNetwork = true;
            try
            {
                switch (kind)
                {
                    case CommandKind.MoveTo:
                    {
                        double lat = r.GetDouble();
                        double lon = r.GetDouble();
                        double h = r.GetDouble();
                        var geo = new GeoPosition(lat, lon, h);
                        // replace, do not append: setWaypointTask adds to the task
                        // graph, so a guest clicking the map twice would otherwise
                        // leave two live waypoints on the host
                        unit.RemoveWaypoints();
                        unit.setWaypointTask(geo, null, WaypointData.WaypointHeightState.Number);
                        Plugin.Log.LogInfo("[Cmd] MoveTo " + unit.name + " -> " + lat.ToString("F3") + "," + lon.ToString("F3"));
                        break;
                    }
                    case CommandKind.AttackUnit:
                    {
                        int targetId = r.GetInt();
                        string ammo = r.GetString(64);
                        int shots = r.GetByte();
                        var target = FindUnit(targetId);
                        if (target == null) { Plugin.Log.LogWarning("[Cmd] attack target missing " + targetId); break; }
                        unit.AddEngageTask(new EngageTask(ammo, target, unit, shots, 0, false, false));
                        Plugin.Log.LogInfo("[Cmd] Attack " + unit.name + " -> " + target.name + " ammo=" + ammo);
                        break;
                    }
                    case CommandKind.SetSpeed:
                    {
                        int telegraph = r.GetInt();
                        unit.setTelegraph(telegraph);
                        break;
                    }
                    case CommandKind.ClearWaypoints:
                    {
                        unit.ClearEngageTasks();
                        break;
                    }
                    case CommandKind.AiTask:
                    {
                        var task = (Ai.TaskKind)r.GetByte();
                        int subjectId = r.GetInt();
                        double lat = r.GetDouble();
                        double lon = r.GetDouble();
                        double h = r.GetDouble();
                        float radius = r.GetFloat();
                        float standOff = r.GetFloat();
                        float bearing = r.GetFloat();
                        var subject = subjectId != 0 ? FindUnit(subjectId) : null;
                        if (task == Ai.TaskKind.None) Ai.AiCommander.Clear(unit);
                        else Ai.AiCommander.ApplyTask(task, unit, subject, new GeoPosition(lat, lon, h), radius, standOff, bearing);
                        Plugin.Log.LogInfo("[Cmd] AiTask " + task + " on " + unit.name + " (from guest)");
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Cmd] apply: " + e.Message);
            }
            finally
            {
                ApplyingFromNetwork = false;
            }
        }

        private static readonly AccessTools.FieldRef<ObjectsManager, System.Collections.Generic.Dictionary<int, ObjectBase>> ObjectsById =
            AccessTools.FieldRefAccess<ObjectsManager, System.Collections.Generic.Dictionary<int, ObjectBase>>("_objectsDictionary");

        private static ObjectBase FindUnit(int id)
        {
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            foreach (var u in om._listOfAllUnits)
                if (u != null && u.UniqueID == id) return u;
            return null;
        }
    }
}
