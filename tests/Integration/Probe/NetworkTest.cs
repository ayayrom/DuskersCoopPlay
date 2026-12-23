using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int resyncs, updates, soakMinute;
    float savedHealth, highestLatency;
    bool originalScanner;
    float frozenAt;
    int pausedFrames;
    Stopwatch soakClock;

    static void Disconnect(Session session)
    {
        var links = (List<Peer>)AccessTools.Field(typeof(Session), "peers").GetValue(session);
        var socket = (Socket)AccessTools.Field(typeof(Peer), "socket").GetValue(links[0]);
        socket.Shutdown(SocketShutdown.Both);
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
                if (inspector) Check(Sync.Checks.Divergences > 0, "Mismatch went undetected");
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

    void Soak()
    {
        Check(Session != null && Session.AllReady && Session.Count == count && Session.Reconnects == 0 &&
            Session.EventOverflows == 0 && World.IsLoaded && GlobalSettings.MissionStarted && !GlobalSettings.GameIsOver,
            "Soak session interrupted");
        if (step == 7)
        {
            if (!Terminal.Available || !Together("soak-start")) return;
            ListenForResults();
            // Match a normal display refresh rate in Unity's headless player.
            Application.targetFrameRate = 60;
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
            int seat = (Session.Slot + Math.Min(minute, 59)) % 4;
            if (minute < 60 && minute == soakMinute)
            {
                if (Host) Issue("close all");
                Focus(seat);
                soakMinute++;
            }
            buttons = seat != 0 && seconds % 60 >= 5 && seconds % 60 < 7 ? (minute % 2 == 0 ? 4 : 8) : 0;
            if (seconds % 60 > 15 && minute < 60)
            {
                Check(results.Count == soakMinute && denied == 0, "Event count at minute " + minute);
                if (seat != 0) Check(Session.Pilots.Owner(seat) == Session.Slot, "Pilot lost at minute " + minute);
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
                    "  managed MiB " + GC.GetTotalMemory(false) / (1024 * 1024));
            }
            if (seconds < 3600) return;
            Check(soakMinute == 60 && results.Count == 60 && denied == 0, "Outstanding commands");
            Check((Session.TickNumber - initialTick) / seconds >= 30, "Average rate below 30 Hz");
            Focus(0);
            Next();
            return;
        }
        if (Session.Pilots.Owner(1) >= 0 || Session.Pilots.Owner(2) >= 0 || Session.Pilots.Owner(3) >= 0 ||
            !Together("soak-end", string.Join("|", results.ToArray()))) return;
        Log("Uninterrupted for " + seconds.ToString("0.00") + " real seconds, 60 shared results and no reconnect");
        Finish("PASS");
    }
}
