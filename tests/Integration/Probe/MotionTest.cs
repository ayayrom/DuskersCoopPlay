using System;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int collisions, motionFrame, impacts;
    float peakSpeed, motionStarted;
    string collisionClip, expectedImpact;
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
                if (!Seen("free", index) && Session.Pilots.Owner(1) != -1) return;
                if (!Together("free")) return;
                // One observer refreshes less often than the host sends worlds.
                if (index == 3)
                {
                    QualitySettings.vSyncCount = 0;
                    Application.targetFrameRate = 30;
                }
                motionFrame = Time.frameCount;
                motionStarted = Time.realtimeSinceStartup;
                Session.Notification += value =>
                {
                    if (value.Kind != EventKind.Effect || value.Effect != MissionEffect.Collision || value.Source != -2)
                        return;
                    impacts++;
                    expectedImpact = GameAudio.GetClip(GameAudio.SoundEnum.Remote_DroneCollide1 + value.Variant).name;
                };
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
                if (!Seen("start-motion", index))
                {
                    first = drone.Position;
                    if (!CheckPose("initial", drone.Native)) return;
                }
                if (!Together("start-motion")) return;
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
                if (!Seen("stopped", index))
                {
                    if (elapsed < 0.75f || drone.Velocity.magnitude > 0.02f) return;
                    Check(Vector3.Distance(first, drone.Position) > 0.03f && peakSpeed > 0.02f, "No velocity");
                    if (!Host)
                    {
                        if (index == 1) Check(Motion.Predictions > 0, "Pilot did not predict");
                        else Check(Motion.Interpolations > 0, "Observer did not interpolate");
                    }
                    if (!CheckPose("stopped", drone.Native)) return;
                }
                if (!Together("stopped")) return;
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
                var ms = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - long.Parse(ReadMarker("correct"))).TotalMilliseconds;
                float fps = (Time.frameCount - motionFrame) / (Time.realtimeSinceStartup - motionStarted);
                Log("Collision speed " + peakSpeed + " correction " + ms + "ms, interpolation " +
                    Motion.Interpolations + ", prediction " + Motion.Predictions + ", FPS " + fps.ToString("0.0"));
                if (index == 3) Check(fps < 36, "Slow observer frame rate not applied");
                Check(ms >= 0 && ms <= 250, "Slow local correction");
                Next();
                break;
            case 12:
                if (!Host && Views.Mode != CameraMode.Drone) Focus(1);
                if (Host && Views.Mode != CameraMode.Schematic) Focus(0);
                if (!Together("listening")) return;
                if (Host) HitDrone(drone.Native);
                Next();
                break;
            case 13:
            case 14:
                var source = (AudioSource)AccessTools.Field(typeof(Drone), "asRCollision").GetValue(World.FindDrone(2).Native);
                bool listen = !Host || step == 14;
                if (source.isPlaying && collisionClip == null)
                {
                    collisionClip = source.clip.name;
                    Log("Heard " + collisionClip + " at " + source.time + "s of " + source.clip.length + "s");
                }
                if (elapsed < 1.2f) return;
                Check(impacts == step - 12 && expectedImpact != null, "Expected one event per collision, got " + impacts);
                Check(collisionClip == (listen ? expectedImpact : null), "Wrong collision audio in " + Views.Mode +
                    " on step " + step + ", expected " + expectedImpact + ", heard " + collisionClip);
                if (!Together("impact-" + step, expectedImpact)) return;
                if (step == 14)
                {
                    Log("High-speed impact matched for pilot and observers in drone view");
                    Finish("PASS");
                    return;
                }
                collisionClip = null;
                if (Host)
                {
                    Focus(2);
                    HitDrone(drone.Native);
                }
                Next();
                break;
        }
    }

    static void HitDrone(Drone target)
    {
        // Isolate impact audio from steering prediction and random wall distance.
        var moving = World.FindDrone(2).Native;
        moving.MoveToPosition(target.Position + Vector3.left * 0.2f);
        moving.CurrentRawSpeed = moving.FixedMaxRawSpeed;
        Check((bool)AccessTools.Method(typeof(Drone), "EnforceNonPenetrationConstraint").Invoke(moving, null),
            "Expected a high-speed drone collision");
        moving.CurrentRawSpeed = 0;
    }
}
