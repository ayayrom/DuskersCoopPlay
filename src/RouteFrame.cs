using System;
using System.Collections.Generic;
using System.IO;
using Duskers.DroneStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Observe the remaining route without running pathfinding or a pending
    // upgrade command on a guest. Temporary waypoints have no shared object ID.
    internal sealed class RouteFrame
    {
        static readonly System.Reflection.FieldInfo path = AccessTools.Field(typeof(StateNavigatingPath), "_currentPath");
        static readonly System.Reflection.FieldInfo destination = AccessTools.Field(typeof(StateNavigatingPath), "_targetWaypoint");
        static readonly System.Reflection.FieldInfo waiting = AccessTools.Field(typeof(StateWaitingForDoorToOpen), "_targetWaypoint");
        static readonly System.Reflection.FieldInfo approach = AccessTools.Field(typeof(StateMoveToAndExecuteCommand), "_targetObject");
        internal string State;
        internal int Room = -1;
        internal Vector2[] Points;

        internal static RouteFrame Capture(DroneBrain brain)
        {
            if (brain == null || brain.CurrentState == "Idle" || string.IsNullOrEmpty(brain.CurrentState)) return null;
            var route = new RouteFrame { State = brain.CurrentState };
            Waypoint target = null;
            if (route.State == "NavigatingPath")
            {
                var nav = brain.StateNavigatingPath;
                target = (Waypoint)destination.GetValue(nav);
                var remaining = (List<Waypoint>)path.GetValue(nav);
                if (remaining != null)
                {
                    route.Points = new Vector2[remaining.Count];
                    for (int i = 0; i < remaining.Count; i++)
                        route.Points[i] = remaining[i].transform.position;
                }
            }
            else if (route.State == "WaitingForDoor")
                target = (Waypoint)waiting.GetValue(brain.StateWaitingForDoorToOpen);
            else if (route.State == "MoveAndExecuteCommand")
            {
                var obj = (GameObject)approach.GetValue(brain.StateMoveToAndExecuteCommand);
                if (obj != null) route.Points = new[] { (Vector2)obj.transform.position };
            }
            if (target != null && target.Room != null)
                route.Room = Array.IndexOf(DungeonManager.Instance.rooms, target.Room);
            return route;
        }

        internal static void Write(BinaryWriter w, DroneBrain brain)
        {
            var route = Capture(brain);
            w.Write(route != null);
            if (route == null) return;
            w.Text(route.State);
            w.Write(route.Room);
            w.Size(route.Points?.Length ?? 0, 2048);
            if (route.Points == null) return;
            foreach (var point in route.Points)
            {
                w.Write(point.x);
                w.Write(point.y);
            }
        }

        internal static RouteFrame Read(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            var route = new RouteFrame {
                State = r.GameName(64), Room = r.Range(-1, 255), Points = new Vector2[r.Size(2048)]
            };
            for (int i = 0; i < route.Points.Length; i++) route.Points[i] = new Vector2(r.Real(), r.Real());
            return route;
        }
    }
}
