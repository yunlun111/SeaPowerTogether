using System;
using System.Collections.Generic;
using HarmonyLib;
using LiteNetLib.Utils;
using SeaPower;
using UnityEngine;

namespace SeaPowerTogether.Sim
{
    /// <summary>
    /// Host -> guest unit state. The guest writes position, attitude, heading,
    /// speed, damage and life state onto its local copies, which the puppet layer
    /// has already frozen.
    ///
    /// A snapshot is deliberately NOT one packet. Each unit costs
    /// <see cref="BytesPerUnit"/> bytes (id + three doubles + four quaternion
    /// floats + heading + velocity + damage + flags), so packing 200 of them would
    /// make a 11.4 KB datagram - roughly ten MTU fragments on an Unreliable send,
    /// and losing any one fragment drops the whole frame. The host instead emits as
    /// many small packets as the unit count needs, rotating a cursor across ticks
    /// when a mission holds more units than one tick can cover. Partial application
    /// is safe because every field written is an absolute value, not a delta.
    ///
    /// Only battle units travel (vessels, submarines, aircraft, helicopters,
    /// land units). Weapons are deliberately left out of this first cut.
    /// Lat/lon are doubles on the wire: a float degree is about a metre of error
    /// at these latitudes and would jitter the horizon-scale map view.
    /// </summary>
    public static class Snapshot
    {
        /// <summary>4 id + 8*3 geo + 4*4 rotation + 4 heading + 4 velocity + 4 damage + 1 flags.</summary>
        public const int BytesPerUnit = 57;

        /// <summary>Payload budget per datagram, comfortably below a 1500 byte MTU.</summary>
        public const int DefaultPayloadBudget = 1000;

        /// <summary>Refill the caller's list with the live unit set. Reused to avoid per-tick allocation.</summary>
        public static void CollectUnits(List<ObjectBase> into)
        {
            into.Clear();
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return;
            foreach (var u in om._listOfAllUnits)
                if (u != null) into.Add(u);
        }

        /// <summary>
        /// Write one packet's worth of units starting at <paramref name="start"/> and
        /// wrapping around the list. Returns how many units went in.
        /// </summary>
        public static int CaptureRange(NetDataWriter w, List<ObjectBase> units, int start, int budgetBytes)
        {
            if (units == null || units.Count == 0) { w.Put((ushort)0); return 0; }

            int capacity = Math.Max(1, budgetBytes / BytesPerUnit);
            int n = Math.Min(capacity, units.Count);

            int begin = w.Length;
            w.Put((ushort)n);
            for (int k = 0; k < n; k++) WriteUnit(w, units[(start + k) % units.Count]);

            int spent = w.Length - begin;
            if (spent > budgetBytes)
                Plugin.Log.LogWarning("[Snap] packet " + spent + "B exceeds budget " + budgetBytes + "B - BytesPerUnit is stale");
            return n;
        }

        private static void WriteUnit(NetDataWriter w, ObjectBase u)
        {
            var geo = u._geoPosition;
            var t = u.transform;
            w.Put(u.UniqueID);
            w.Put(geo._latitude);
            w.Put(geo._longitude);
            w.Put(geo._height);
            w.Put(t.rotation.x); w.Put(t.rotation.y); w.Put(t.rotation.z); w.Put(t.rotation.w);
            w.Put(u.Heading.Value);
            w.Put(u.Velocity.Value);
            w.Put(u._overallDamage);
            byte flags = 0;
            if (u.IsDestroyed) flags |= 1;
            if (u.Disabled) flags |= 2;
            w.Put(flags);
        }

        private static ObjectBase FindUnit(int id)
        {
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return null;
            foreach (var u in om._listOfAllUnits)
                if (u != null && u.UniqueID == id) return u;
            return null;
        }

        public static void Apply(NetDataReader r)
        {
            if (!Plugin.Instance.Session.IsLive) return;
            if (!Singleton<ObjectsManager>.InstanceExists(false)) return;

            int count = r.GetUShort();
            var center = Globals._currentCenterTile;
            for (int i = 0; i < count; i++)
            {
                int id = r.GetInt();
                double lat = r.GetDouble();
                double lon = r.GetDouble();
                double height = r.GetDouble();
                var rot = new Quaternion(r.GetFloat(), r.GetFloat(), r.GetFloat(), r.GetFloat());
                float heading = r.GetFloat();
                float velocity = r.GetFloat();
                float damage = r.GetFloat();
                byte flags = r.GetByte();

                var u = FindUnit(id);
                if (u == null) continue;

                var geo = u._geoPosition;
                geo._latitude = lat;
                geo._longitude = lon;
                geo._height = height;
                u._geoPosition = geo;
                u.transform.position = Utils.longLatToLocalV3(geo, center);
                u.transform.rotation = rot;
                try { u.Heading.Value = heading; } catch { }
                try { u.Velocity.Value = velocity; } catch { }
                u._overallDamage = damage;
                if ((flags & 1) != 0 && !u.IsDestroyed) u.IsDestroyed = true;
                if ((flags & 2) != 0 && !u.Disabled) u.Disabled = true;
            }
        }
    }
}
