using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // The probe prefers unvisited rooms, then the least recently visited.
    // Store visit ages so the new host can use its own Unity clock.
    internal sealed class ProbeFrame
    {
        static FieldInfo Field(string name) => AccessTools.Field(typeof(ProbeItem), name);
        static readonly FieldInfo history = Field("_previousRoomsWithTime");
        static readonly FieldInfo route = Field("_currentPath");
        static readonly FieldInfo current = Field("_currentWaypoint");
        static readonly FieldInfo pause = Field("_roomChangePauseTimer");
        static readonly FieldInfo notice = Field("timerUntilNextDamageNotification");
        static readonly FieldInfo hurt = Field("isInTakingDamageState");
        static readonly AccessTools.FieldRef<DropableItem, DroneUIObject> overlay =
            AccessTools.FieldRefAccess<DropableItem, DroneUIObject>("droneUIObject");
        float wait, cooldown, maximum;
        bool alert, hidden;
        int[] visited;
        float[] age;
        Vector2[] points;

        // The native Update also explores rooms and chooses the next waypoint.
        // On a guest advance only its local visuals and audio.
        internal static void Render(ProbeItem probe)
        {
            if (probe.IsConnectedToBoardingShip && overlay(probe) != null)
                overlay(probe).SetOverlayAlpha(DungeonManager.Instance.BoardingVessel.ShipAlpha);
            if (GlobalSettings.IsGamePaused) return;
            if (GlobalSettings.cameraMode == CameraMode.Drone && probe.hoverAudio != null)
                probe.hoverAudio.volume = GameAudio.RemoteVolume;
            DropFlash.Render(probe);
        }

        internal static void Write(BinaryWriter w, ProbeItem probe)
        {
            w.Write(probe.IsHidden);
            w.Write(probe.TotalHitpoints);
            w.Write((float)pause.GetValue(probe));
            w.Write((float)notice.GetValue(probe));
            w.Write((bool)hurt.GetValue(probe));
            var visits = (Dictionary<Room, float>)history.GetValue(probe);
            w.Size(visits.Count, 256);
            foreach (var pair in visits)
            {
                w.Write(FrameIndex<Room>.Find(DungeonManager.Instance.rooms, pair.Key));
                w.Write(Time.time - pair.Value);
            }
            var path = (List<Waypoint>)route.GetValue(probe);
            w.Size(path?.Count ?? 0, 2048);
            if (path == null) return;
            foreach (var waypoint in path)
            {
                w.Write(waypoint.transform.position.x);
                w.Write(waypoint.transform.position.y);
            }
        }

        internal static ProbeFrame Read(BinaryReader r)
        {
            var frame = new ProbeFrame {
                hidden = r.ReadBoolean(), maximum = r.Real(0), wait = r.Real(), cooldown = r.Real(),
                alert = r.ReadBoolean(), visited = new int[r.Size(256)]
            };
            frame.age = new float[frame.visited.Length];
            for (int i = 0; i < frame.visited.Length; i++)
            {
                frame.visited[i] = r.Range(0, 255);
                frame.age[i] = r.Real(0, 10000000);
            }
            frame.points = new Vector2[r.Size(2048)];
            for (int i = 0; i < frame.points.Length; i++) frame.points[i] = new Vector2(r.Real(), r.Real());
            return frame;
        }

        internal void Apply(ProbeItem probe)
        {
            if (probe.IsHidden != hidden) Authority.Set(probe, "IsHidden", hidden);
            if (probe.TotalHitpoints != maximum) probe.OverrideTotalHitpoints(maximum);
            pause.SetValue(probe, wait);
            notice.SetValue(probe, cooldown);
            hurt.SetValue(probe, alert);
            if (!GameSync.Rebuilding) return;
            var visits = (Dictionary<Room, float>)history.GetValue(probe);
            visits.Clear();
            var rooms = DungeonManager.Instance.rooms;
            for (int i = 0; i < visited.Length; i++)
            {
                if (visited[i] >= rooms.Length) throw new InvalidDataException("Unknown probe room.");
                visits[rooms[visited[i]]] = Time.time - age[i];
            }
            route.SetValue(probe, null);
            current.SetValue(probe, null);
            var path = RouteFrame.ResolvePath(points);
            if (path == null) return;
            route.SetValue(probe, path);
            current.SetValue(probe, path[0]);
        }
    }
}
