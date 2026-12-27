using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int resyncs, updates, soakMinute;
    int verifiedMinutes;
    readonly int soakMinutes = Environment.GetEnvironmentVariable("COOP_ENDURANCE") == "1" ? 120 : 60;
    float savedHealth, highestLatency;
    bool originalScanner;
    float frozenAt;
    int pausedFrames;
    Stopwatch soakClock;

    static void Disconnect(Session session)
    {
        var links = (List<Peer>)AccessTools.Field(typeof(Session), "peers").GetValue(session);
        var link = links[0].Link;
        if (link is LanLink lan) lan.Socket.Shutdown(SocketShutdown.Both);
        else SimulatedLobby.Connection.Disconnect();
    }

    void Recovery()
    {
        Check(Session != null && Session.EventOverflows == 0, "Network session lost events");
        if (Session.Synchronizing && MissionControl.IsPaused && step == 10)
        {
            if (pausedFrames++ == 0) frozenAt = MissionControl.Seconds;
            Check(Mathf.Abs(MissionControl.Seconds - frozenAt) < 0.05f, "Clock moved during a sync pause");
        }
        highestLatency = Mathf.Max(highestLatency, Session.RoundTrip);
        var drone = World.FindDrone(1);
        var inspector = index == 1;
        var room = World.BoardingRoom.Native;
        switch (step)
        {
            case 7:
                if (!Session.AllReady || !Terminal.Available || Session.UpdatesPerSecond < 5 || !Together("online")) return;
                ListenForResults();
                var net = Terminal.Execute("coop net");
                Check(net.Status == ActionStatus.Cancelled && net.Reason.Contains("Resyncs") &&
                    Session.SendRate > 0 && Session.ReceiveRate > 0, "Console diagnostics");
                if (inspector) Focus(1);
                Next();
                break;
            case 8:
                int pilot = Session.Pilots.Owner(1);
                if (pilot < 0 || Session.Players[pilot] != "Player 1" || !Together("controlled")) return;
                if (inspector)
                {
                    buttons = 8;
                    for (int i = 0; i < 12; i++) Issue("gather 1 list");
                }
                angle = drone.Native.transform.eulerAngles.z;
                Next();
                break;
            case 9:
                if (results.Count < 12 || Mathf.Abs(Mathf.DeltaAngle(angle, drone.Native.transform.eulerAngles.z)) < 1f) return;
                buttons = 0;
                if (!Together("delivered", string.Join("|", results.ToArray()))) return;
                savedHealth = drone.Health;
                originalScanner = room.scannerBroken;
                first = drone.Position;
                resyncs = Session.Resyncs;
                updates = Session.FullUpdates;
                if (!Host)
                {
                    var prior = (WorldFrame)AccessTools.Field(typeof(Reconciliation), "previous").GetValue(Sync.Checks);
                    var gatherer = (GathererUpgrade)drone.Upgrade(DroneUpgradeType.Gatherer);
                    var gear = Array.Find(Array.Find(prior.Drones, d => d.Number == 1).Gear,
                        g => g.DroneType == DroneUpgradeType.Gatherer);
                    Check(prior.Salvage.MatchesCargo() && gear.Matches(gatherer), "False cargo or cooldown mismatch");
                    gatherer.jumpFuel++;
                    gatherer.CooldownTimer += 5;
                    Check(!prior.Salvage.MatchesCargo() && !gear.Matches(gatherer), "Missed cargo or cooldown drift");
                    drone.Native.MoveToPosition(drone.Position + Vector3.right * 6);
                    drone.Native.OverrideCurrentHitpoints(1);
                    room.scannerBroken = !originalScanner;
                    World.FindDrone(2).Native.InternalID += 321;
                    drone.Upgrade(DroneUpgradeType.Gatherer).Id += 432;
                }
                Next();
                break;
            case 10:
                // The native console re-enables input in its own Update after the clock resumes.
                if (pausedFrames < 2 || Session.Synchronizing || MissionControl.IsPaused || !Terminal.Available ||
                    Session.Resyncs <= resyncs && (Host || inspector) || inspector && Session.FullUpdates <= updates ||
                    Vector3.Distance(first, drone.Position) > 0.05f || drone.Health != savedHealth ||
                    room.scannerBroken != originalScanner) return;
                if (inspector)
                {
                    Check(Sync.Checks.Divergences > 0, "Mismatch went undetected");
                    Check(!Session.ApplyingSnapshot, "Repair left a boarding snapshot pending");
                }
                Check(Session.Pilots.Owner(1) >= 0 && Session.Players[Session.Pilots.Owner(1)] == "Player 1",
                    "Sync pause lost the pilot");
                if (!Together("repaired", World.FindDrone(2).Native.InternalID + "/" + savedHealth +
                    "/" + drone.Upgrade(DroneUpgradeType.Gatherer).Id)) return;
                updates = Session.FullUpdates;
                resyncs = Session.Resyncs;
                if (inspector)
                {
                    var refresh = Terminal.Execute("coop sync");
                    Check(refresh.Reason.Contains("full"), "No manual recovery: " + refresh.Reason);
                }
                Next();
                break;
            case 11:
                if (Session.Synchronizing || MissionControl.IsPaused ||
                    inspector && Session.FullUpdates <= updates || Host && Session.Resyncs <= resyncs ||
                    !Together("explicit")) return;
                if (inspector)
                {
                    Check(!Session.ApplyingSnapshot, "Manual sync left a boarding snapshot pending");
                    Focus(0);
                    Disconnect(Session);
                }
                Next();
                break;
            case 12:
                if (Host && Session.Count < count && !Seen("changed-host"))
                {
                    Ok(drone.Damage(6));
                    room.scannerBroken = !originalScanner;
                    Mark("changed-host");
                }
                if (!Seen("changed-host") || Session.Count != count || Session.Reconnecting ||
                    Session.Synchronizing || MissionControl.IsPaused || !Terminal.Available ||
                    !Session.AllReady || (Host || inspector) && Session.Reconnects == 0 ||
                    drone.Health != savedHealth - 6 || room.scannerBroken == originalScanner ||
                    Session.Pilots.Owner(1) != -1 || !Together("rejoined")) return;
                if (inspector) Issue("gather 1 list");
                Next();
                break;
            case 13:
                if (results.Count < 13 || !Together("received")) return;
                Check(denied == 0 && results.Count == 13 && Session.EventOverflows == 0, "Replay after reconnect");
                if (scenario == "impaired") Check(highestLatency >= 0.13f, "Impairment missing");
                Log("13 commands, resyncs " + Session.Resyncs + ", refreshes " + Session.FullUpdates +
                    ", max RTT " + highestLatency + "s, updates/s " + Session.UpdatesPerSecond +
                    ", sync pauses " + Session.SyncPauses + ", paused frames " + pausedFrames +
                    ", mismatch " + Sync.Checks.Reason);
                Finish("PASS");
                break;
        }
    }

    static string Sample(Action<BinaryWriter> write)
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            write(writer);
            return Convert.ToBase64String(stream.ToArray());
        }
    }

    // Nearly identical coordinates can round to different display strings.
    // Measure the actual position and heading errors in world space.
    bool CheckPose(string key, Drone drone, float distance = 0.005f, float degrees = 0.1f)
    {
        string marker = "pose-" + key;
        if (Host)
        {
            Mark(marker, Sample(w =>
            {
                w.Write(drone.Position.x);
                w.Write(drone.Position.y);
                w.Write(drone.transform.eulerAngles.z);
            }));
            return true;
        }
        if (!Seen(marker)) return false;
        string data = ReadMarker(marker);
        using (var r = new BinaryReader(new MemoryStream(Convert.FromBase64String(data))))
        {
            float offset = new Vector2(drone.Position.x - r.ReadSingle(), drone.Position.y - r.ReadSingle()).magnitude;
            float angle = Mathf.Abs(Mathf.DeltaAngle(drone.transform.eulerAngles.z, r.ReadSingle()));
            string errors = key + " offset " + offset + " angle " + angle;
            Check(offset < distance && angle < degrees, "Pose mismatch " + errors);
            if (scenario != "soak") Log("Measured " + errors);
        }
        return true;
    }

    // These writers include schematic-only animation data. Use the same
    // perspective for this synchronous sample without switching cameras.
    static string SampleGeometry(Action<BinaryWriter> write)
    {
        var mode = GlobalSettings.cameraMode;
        try
        {
            GlobalSettings.cameraMode = CameraMode.Drone;
            return Sample(write);
        }
        finally { GlobalSettings.cameraMode = mode; }
    }

    // Inspect live objects after steering has settled. Never compare a
    // received network buffer with itself or include local camera state.
    bool CheckWorld(int minute)
    {
        if (!Together("pilots" + minute, Sample(Session.Pilots.Write))) return false;
        for (int n = 1; n <= 3; n++)
        {
            var drone = World.FindDrone(n).Native;
            string key = "drone" + n + "-" + minute;
            if (!Together(key, Sample(w =>
            {
                w.Write(drone.InternalID);
                w.Write(drone.CurrentHitPoints);
                w.Write(drone.IsDead);
                w.Write(drone.Upgrades.Count);
                foreach (var gear in drone.Upgrades)
                {
                    w.Write(gear?.Id ?? -1);
                    w.Write((gear as IStorageUpgrade)?.Quantity ?? -1);
                }
            }))) return false;
            if (!CheckPose(key, drone, 0.05f, 1)) return false;
        }
        return Together("rooms" + minute, SampleGeometry(w =>
        {
            foreach (var room in World.Rooms) RoomFrame.Write(w, room);
        })) && Together("doors" + minute, SampleGeometry(w =>
        {
            foreach (var door in World.Doors) DoorFrame.Write(w, door);
        }));
    }

    void Soak()
    {
        Check(Session != null && Session.AllReady && Session.Count == count && Session.Reconnects == 0 &&
            Session.EventOverflows == 0 && World.IsLoaded && GlobalSettings.MissionStarted && !GlobalSettings.GameIsOver,
            "Soak session interrupted");
        if (step == 7)
        {
            if (!Terminal.Available || !Together("soak-start")) return;
            ListenForResults();
            ConfigureTestRate(true);
            initialTick = Session.TickNumber;
            soakClock = Stopwatch.StartNew();
            Next();
            return;
        }

        double seconds = soakClock.Elapsed.TotalSeconds;
        highestLatency = Mathf.Max(highestLatency, Session.RoundTrip);
        if (step == 8)
        {
            int minute = (int)(seconds / 60);
            // Cycle through the three seats and schematic view. Between
            // handoffs rotate briefly, then hold the view at rest.
            int seat = (Session.Slot + Math.Min(minute, soakMinutes - 1)) % 4;
            if (minute < soakMinutes && minute == soakMinute)
            {
                if (Host) Issue("close all");
                Focus(seat);
                soakMinute++;
            }
            buttons = seat != 0 && seconds % 60 >= 5 && seconds % 60 < 7 ? (minute % 2 == 0 ? 4 : 8) : 0;
            if (seconds % 60 > 15 && minute < soakMinutes)
            {
                Check(results.Count == soakMinute && denied == 0, "Event count at minute " + minute);
                if (seat != 0) Check(Session.Pilots.Owner(seat) == Session.Slot, "Pilot lost at minute " + minute);
                if (minute == verifiedMinutes && seconds % 60 > 20 && CheckWorld(minute)) verifiedMinutes++;
            }
            if (frames % 300 == 0 && seconds > 10)
                Check(Session.UpdatesPerSecond > 0, "World stream stalled");
            if (minute >= 1 && !Seen("minute" + minute, index))
            {
                Mark("minute" + minute);
                Log("Minute " + minute + "  tick " + Session.TickNumber + "  Hz " +
                    ((Session.TickNumber - initialTick) / seconds).ToString("0.0") +
                    "  FPS " + (frames / seconds).ToString("0.0") + "  max RTT " +
                    (highestLatency * 1000).ToString("0") + " ms  resyncs " + Session.Resyncs +
                    "  world checks " + verifiedMinutes +
                    "  managed MiB " + GC.GetTotalMemory(false) / (1024 * 1024));
            }
            if (seconds < soakMinutes * 60) return;
            Check(soakMinute == soakMinutes && results.Count == soakMinutes && denied == 0, "Outstanding commands");
            Check(verifiedMinutes == soakMinutes, "Missing world comparisons");
            double rate = (Session.TickNumber - initialTick) / seconds;
            Check(rate >= 30 && rate <= 60, "Average update rate outside 30–60 Hz");
            Focus(0);
            Next();
            return;
        }
        if (Session.Pilots.Owner(1) >= 0 || Session.Pilots.Owner(2) >= 0 || Session.Pilots.Owner(3) >= 0 ||
            !Together("soak-end", string.Join("|", results.ToArray()))) return;
        Log("Uninterrupted for " + seconds.ToString("0.00") + " real seconds, " + soakMinutes + " shared results and no reconnect");
        Finish("PASS");
    }
}
