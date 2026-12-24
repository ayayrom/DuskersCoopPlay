using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duskers.DroneStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Observe the remaining route without running pathfinding or a pending
    // upgrade command on a guest. Temporary waypoints have no shared object ID.
    internal sealed partial class RouteFrame
    {
        static readonly System.Reflection.FieldInfo path = AccessTools.Field(typeof(StateNavigatingPath), "_currentPath");
        static readonly System.Reflection.FieldInfo destination = AccessTools.Field(typeof(StateNavigatingPath), "_targetWaypoint");
        static readonly System.Reflection.FieldInfo waiting = AccessTools.Field(typeof(StateWaitingForDoorToOpen), "_targetWaypoint");
        static readonly System.Reflection.FieldInfo approach = AccessTools.Field(typeof(StateMoveToAndExecuteCommand), "_targetObject");
        static readonly FieldInfo retry = AccessTools.Field(typeof(StateWaitingForDoorToOpen), "_roomPathReCheckTimer");
        static readonly FieldInfo machine = AccessTools.Field(typeof(DroneBrain), "_stateMachine");
        static readonly FieldInfo busy = AccessTools.Field(typeof(Drone), "currentlyProcessingACommand");
        static readonly FieldInfo manual = AccessTools.Field(typeof(Drone), "_underPlayerControl");
        internal string State;
        bool warned, timing;
        float remainingTime, closest;
        static readonly FieldInfo[] rotation = Array.ConvertAll(new[] {
            "_startAngleRads", "_desiredAngleRads", "_rotateStep", "_rotateSpeed"
        }, field => AccessTools.Field(typeof(DroneBrain), field));
        float[] turn;
        internal int Room = -1;
        internal Vector2[] Points;

        internal static RouteFrame Capture(DroneBrain brain)
        {
            if (brain == null || brain.CurrentState == "Idle" || string.IsNullOrEmpty(brain.CurrentState)) return null;
            var route = new RouteFrame { State = brain.CurrentState, warned = brain.WarnedAboutDoors };
            Waypoint target = null;
            if (brain.IsRotating) route.turn = Array.ConvertAll(rotation, field => (float)field.GetValue(brain));
            if (route.State == "NavigatingPath")
            {
                var nav = brain.StateNavigatingPath;
                route.CaptureTimer(nav);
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
            {
                target = (Waypoint)waiting.GetValue(brain.StateWaitingForDoorToOpen);
                route.remainingTime = (float)retry.GetValue(brain.StateWaitingForDoorToOpen);
            }
            else if (route.State == "MoveAndExecuteCommand")
            {
                var obj = (GameObject)approach.GetValue(brain.StateMoveToAndExecuteCommand);
                route.CaptureTimer(brain.StateMoveToAndExecuteCommand);
                if (obj != null)
                {
                    route.Points = new[] { (Vector2)obj.transform.position };
                    route.CaptureApproach(brain, obj);
                }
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
            w.Write(route.warned);
            w.Write(route.timing);
            w.Write(route.remainingTime);
            w.Write(route.closest);
            w.Write(route.turn != null);
            if (route.turn != null) foreach (float component in route.turn) w.Write(component);
            if (route.State == "MoveAndExecuteCommand") route.WriteApproach(w);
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
                State = r.GameName(64), Room = r.Range(-1, 255), warned = r.ReadBoolean(), timing = r.ReadBoolean(),
                remainingTime = r.Real(), closest = r.Real(0)
            };
            if (r.ReadBoolean()) route.turn = new[] { r.Real(), r.Real(), r.Real(0, 1), r.Real(0, 10000000) };
            if (route.State == "MoveAndExecuteCommand") route.ReadApproach(r);
            route.Points = new Vector2[r.Size(2048)];
            for (int i = 0; i < route.Points.Length; i++) route.Points[i] = new Vector2(r.Real(), r.Real());
            return route;
        }

        void CaptureTimer(object state)
        {
            Type type = state.GetType();
            timing = (bool)AccessTools.Field(type, "_initializedObjectiveTimer").GetValue(state);
            if (!timing) return;
            remainingTime = (float)AccessTools.Field(type, "_objectiveTimer").GetValue(state);
            closest = (float)AccessTools.Field(type, "_closestDistanceToTarget").GetValue(state);
        }

        void RestoreTimer(object state)
        {
            if (!timing) return;
            Type type = state.GetType();
            AccessTools.Field(type, "_initializedObjectiveTimer").SetValue(state, true);
            AccessTools.Field(type, "_objectiveTimer").SetValue(state, remainingTime);
            AccessTools.Field(type, "_closestDistanceToTarget").SetValue(state, closest);
        }

        // Only a promoted host enters native states. A path through temporary
        // waypoints can be recomputed locally when an exact match is unavailable.
        internal void Resume(Drone drone, Waypoint marker)
        {
            var brain = drone.brain;
            if (brain == null || drone.IsDead || drone.IsInSpace || drone.isBeingPulledOut) return;
            RestoreRoute(drone, brain, marker);
            if (brain.CurrentState != State) return;
            if (turn == null) brain.ClearRotating();
            else
            {
                for (int i = 0; i < rotation.Length; i++) rotation[i].SetValue(brain, turn[i]);
                Authority.Set(brain, "IsRotating", true);
            }
        }

        void RestoreRoute(Drone drone, DroneBrain brain, Waypoint marker)
        {
            if (State == "MoveAndExecuteCommand")
            {
                if (!ResumeApproach(drone)) drone.SetUnderPlayerControl();
                return;
            }
            if (State != "NavigatingPath" && State != "WaitingForDoor") return;
            var rooms = DungeonManager.Instance.rooms;
            if (Room < 0 || Room >= rooms.Length) return;
            var end = NavigationHelper.GetMainRoomWaypoint(rooms[Room]);
            if (end == null) return;
            manual.SetValue(drone, false);
            busy.SetValue(drone, true);
            brain.WarnedAboutDoors = warned;
            var states = (StateMachine)machine.GetValue(brain);
            if (State == "WaitingForDoor")
            {
                var wait = brain.StateWaitingForDoorToOpen;
                wait.Initialize(end);
                states.ChangeState(wait);
                retry.SetValue(wait, remainingTime);
                return;
            }
            var nav = brain.StateNavigatingPath;
            nav.Initialize(end);
            states.ChangeState(nav);
            RestoreTimer(nav);
            var restored = ResolvePath(Points, marker);
            if (restored == null) return;
            path.SetValue(nav, restored);
            brain.InitializeRotation(restored[0].transform.position);
        }

        internal static List<Waypoint> ResolvePath(Vector2[] points, Waypoint marker = null)
        {
            if (points == null || points.Length == 0) return null;
            var all = NavigationHelper.GetWaypoints();
            var result = new List<Waypoint>(points.Length);
            foreach (var point in points)
            {
                var match = marker != null && ((Vector2)marker.transform.position - point).sqrMagnitude < 0.0001f
                    ? marker : all.Find(w => w != null && ((Vector2)w.transform.position - point).sqrMagnitude < 0.0001f);
                if (match == null) return null;
                result.Add(match);
            }
            return result;
        }
    }
}
