using System;
using System.Collections;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using Navigation = DuskersAPI.Navigation;

namespace CoopPlay
{
    // The drone brain stores a single destination. DuskersAPI separately
    // queues subsequent rooms, optional points and door wait deadlines.
    internal sealed class ApiRoute
    {
        static readonly FieldInfo routes = AccessTools.Field(typeof(Navigation), "routes");
        static readonly Type trip = routes.FieldType.GetGenericArguments()[0];
        static FieldInfo Field(string name) => AccessTools.Field(trip, name);
        static readonly FieldInfo drone = Field("Drone"), stops = Field("Stops"), index = Field("Index"),
            state = Field("State"), reached = Field("Reached"), waiting = Field("WaitingSince"), marker = Field("Marker");
        static readonly MethodInfo cancel = AccessTools.Method(typeof(Navigation), "Cancel"),
            validate = AccessTools.Method(typeof(RouteStop), "Validate");

        struct Stop
        {
            internal int Room;
            internal Vector2? Point;
            internal float Timeout;
        }

        Stop[] remaining;
        bool arrived;
        float since;

        internal static void Write(BinaryWriter w, Drone actor)
        {
            foreach (var entry in (IList)routes.GetValue(null))
            {
                if (((DroneHandle)drone.GetValue(entry)).InstanceId != actor.GetInstanceID()) continue;
                var list = (RouteStop[])stops.GetValue(entry);
                int first = (int)index.GetValue(entry);
                if (first >= list.Length) break;
                w.Size(list.Length - first, 1024);
                w.Write((bool)reached.GetValue(entry));
                w.Write((float)waiting.GetValue(entry));
                for (int i = first; i < list.Length; i++)
                {
                    var stop = list[i];
                    w.Write(Array.IndexOf(DungeonManager.Instance.rooms, stop.Room.Native));
                    w.Write(stop.DoorTimeout);
                    w.Write(stop.Point.HasValue);
                    if (stop.Point.HasValue) { w.Write(stop.Point.Value.x); w.Write(stop.Point.Value.y); }
                }
                return;
            }
            w.Size(0, 1024);
        }

        internal static ApiRoute Read(BinaryReader r)
        {
            int length = r.Size(1024);
            if (length == 0) return null;
            var route = new ApiRoute { remaining = new Stop[length], arrived = r.ReadBoolean(), since = r.Real(-1, 10000000) };
            for (int i = 0; i < length; i++)
            {
                var stop = new Stop { Room = r.Range(0, 255), Timeout = r.Real(0, float.MaxValue) };
                if (r.ReadBoolean()) stop.Point = new Vector2(r.Real(), r.Real());
                route.remaining[i] = stop;
            }
            return route;
        }

        // Restore the queue without issuing another navigate order. The
        // existing native state resumes the current leg, including door waits.
        internal Waypoint Resume(Drone actor)
        {
            if (actor.IsDead || actor.IsInSpace || actor.isBeingPulledOut || actor.brain == null) return null;
            var handle = World.FindDrone(actor.DroneNumber);
            if (handle == null || handle.Native != actor) return null;
            var rooms = World.Rooms;
            var list = new RouteStop[remaining.Length];
            for (int i = 0; i < remaining.Length; i++)
            {
                var stop = remaining[i];
                var native = DungeonManager.Instance.rooms;
                if (stop.Room >= native.Length) throw new InvalidDataException("Unknown navigation room.");
                var room = Array.Find(rooms, r => r.Native == native[stop.Room]);
                list[i] = new RouteStop(room, stop.Point, stop.Timeout);
                if (validate.Invoke(list[i], null) != null) return null;
            }
            cancel.Invoke(null, new object[] { actor });
            var entry = Activator.CreateInstance(trip, true);
            drone.SetValue(entry, handle);
            stops.SetValue(entry, list);
            state.SetValue(entry, actor.brain.StateNavigatingPath);
            reached.SetValue(entry, arrived);
            waiting.SetValue(entry, since);
            ((IList)routes.GetValue(null)).Add(entry);
            if (arrived || !list[0].Point.HasValue) return null;
            var target = new GameObject("CoopPlay destination") { hideFlags = HideFlags.HideAndDontSave };
            target.transform.position = list[0].Point.Value;
            var waypoint = target.AddComponent<Waypoint>();
            waypoint.Room = list[0].Room.Native;
            waypoint.WaypointType = WaypointTypeEnum.Temp;
            marker.SetValue(entry, waypoint);
            return waypoint;
        }
    }
}
