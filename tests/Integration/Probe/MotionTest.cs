using System;
using System.IO;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int collisions;
    float peakSpeed;
    MotionSync Motion => ((GameSync)AccessTools.Field(typeof(CoopPlay.Plugin), "sync").GetValue(plugin)).Motion;

    void MotionTest()
    {
        Check(Session != null, "Disconnected during motion test");
        var drone = World.FindDrone(1);
        float elapsed = Time.realtimeSinceStartup - started;
        peakSpeed = Mathf.Max(peakSpeed, drone.Velocity.magnitude);
        switch (step)
        {
            case 7:
                if (Session.Pilots.Owner(1) != -1 || !Together("free")) return;
                if (Host)
                {
                    var mod = (ModContext)AccessTools.Field(typeof(CoopPlay.Plugin), "mod").GetValue(plugin);
                    DuskersAPI.Navigation.Collision.Subscribe(mod, c => { if (c.Drone.Number == 1) collisions++; });
                    drone.Native.SetRotation(Quaternion.Euler(0, 0, -90));
                }
                if (index == 1) Focus(1);
                Next();
                break;
            case 8:
                int pilot = Session.Pilots.Owner(1);
                if (pilot < 0 || Session.Players[pilot] != "Player 1" || elapsed < 0.4f) return;
                first = drone.Position;
                if (!Together("start-motion", first.ToString("F2"))) return;
                if (index == 1) buttons = 1;
                Next();
                break;
            case 9:
                if (Host && collisions > 0) Mark("collision");
                if (!Seen("collision") && elapsed < 6) return;
                if (index == 1) buttons = 0;
                Check(Seen("collision"), "No collision detected, speed " + peakSpeed + " position " + drone.Position);
                Next();
                break;
            case 10:
                if (elapsed < 0.75f || drone.Velocity.magnitude > 0.02f) return;
                Check(Vector3.Distance(first, drone.Position) > 0.03f && peakSpeed > 0.02f, "No velocity");
                if (!Host)
                {
                    if (index == 1) Check(Motion.Predictions > 0, "Pilot did not predict");
                    else Check(Motion.Interpolations > 0, "Observer did not interpolate");
                }
                Mark("stopped", drone.Position.ToString("F2"));
                if (!Together("stopped", File.ReadAllText(Marker("stopped", index)))) return;
                if (Host)
                {
                    drone.Native.MoveToPosition(first);
                    drone.Native.SetRotation(Quaternion.Euler(0, 0, 57));
                    Mark("correct", DateTime.UtcNow.Ticks.ToString());
                }
                else
                {
                    drone.Native.MoveToPosition(first + Vector3.left * 0.8f);
                    drone.Native.SetRotation(Quaternion.Euler(0, 0, -75));
                }
                Next();
                break;
            case 11:
                if (!Seen("correct") || Vector3.Distance(first, drone.Position) > 0.015f ||
                    Mathf.Abs(Mathf.DeltaAngle(57, drone.Native.transform.eulerAngles.z)) > 0.1f) return;
                var ms = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - long.Parse(File.ReadAllText(Marker("correct", 0)))).TotalMilliseconds;
                Log("Collision speed " + peakSpeed + " correction " + ms + "ms, interpolation " +
                    Motion.Interpolations + ", prediction " + Motion.Predictions);
                Check(ms >= 0 && ms <= 250, "Slow local correction");
                Next();
                break;
            case 12:
                if (Together("finish")) Finish("PASS");
                break;
        }
    }
}
