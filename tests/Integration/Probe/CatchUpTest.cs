using System;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static bool holdWorld, holdConnection, holdFirst;
    float pauseStarted, pauseLength;
    int pauses, notedDrone;

    // Keep TCP and the guest's input stream alive while its game thread is
    // unable to install a snapshot. Only this scenario installs the hooks.
    [HarmonyPatch(typeof(GameSync), "Follow")]
    static class StallApplication
    {
        static bool Prefix() => !holdWorld && !(holdFirst && GlobalSettings.MissionStarted);
    }

    [HarmonyPatch(typeof(Session), "Connect")]
    static class DelayReconnect
    {
        static bool Prefix() => !holdConnection;
    }

    void CatchUpTest()
    {
        Check(Session != null, "Session lost during catch-up");
        const int pilot = 1;
        var player = GlobalSettings.GameState?.ThePlayer;
        switch (step)
        {
            case 7:
                if (!Terminal.Available || !Together("ready")) return;
                // Seed distinct pre-existing notes in the isolated profiles.
                notedDrone = World.FindDrone(1).PersistentId;
                ModStorage.Open(DuskersAPI.Plugin.PluginId, SaveScope.Campaign).Write("fleet.note." + notedDrone, "Local " + index);
                Check(Fleet.Note(notedDrone) == "Local " + index, "Missing local note");
                if (index == pilot) Focus(2);
                Next();
                break;
            case 8:
                int owner = Session.Pilots.Owner(2);
                // A slow load can cause a real repair before the deliberate
                // stall. Give that repair its normal pause cooldown.
                if (Host && (Session.Synchronizing || Time.realtimeSinceStartup <
                    (float)AccessTools.Field(typeof(Session), "nextPause").GetValue(Session))) return;
                if (owner < 0 || Session.Players[owner] != "Player 1" || !Together("seated")) return;
                savedHealth = World.FindDrone(2).Health;
                pauses = Session.SyncPauses;
                if (index == pilot) holdWorld = true;
                Next();
                break;
            case 9:
                if (!Together("stalled")) return;
                if (Host && !Seen("hit"))
                {
                    Ok(World.FindDrone(2).Damage(6));
                    Mark("hit");
                }
                if (!Session.Synchronizing) return;
                pauseStarted = Time.realtimeSinceStartup;
                frozenAt = MissionControl.Seconds;
                Next();
                break;
            case 10:
                if (Session.Synchronizing)
                {
                    if (!holdWorld)
                        Check(MissionControl.IsPaused && Mathf.Abs(MissionControl.Seconds - frozenAt) < 0.05f,
                            "Mission ran while waiting for a stalled guest");
                    return;
                }
                pauseLength = Time.realtimeSinceStartup - pauseStarted;
                Check(pauseLength > 1.7f && pauseLength < 2.4f, "Stall deadline " + pauseLength);
                holdWorld = false;
                Next();
                break;
            case 11:
                if (!Seen("caught-up", index))
                {
                    if (MissionControl.IsPaused || World.FindDrone(2).Health != savedHealth - 6 ||
                        MissionControl.Seconds <= frozenAt + 0.1f || !Terminal.Available) return;
                    Check(Session.SyncPauses == pauses + 1 && Session.Pilots.Owner(2) >= 0 &&
                        Session.Players[Session.Pilots.Owner(2)] == "Player 1", "Stall changed ownership");
                    Mark("caught-up");
                }
                if (!Together("caught-up")) return;
                Log("Stalled application recovered after " + pauseLength.ToString("0.00") + "s of shared pause");
                if (Host) Ok(MissionControl.Pause());
                Next();
                break;
            case 12:
                if (!MissionControl.IsPaused || !Together("manual")) return;
                updates = Session.FullUpdates;
                Next();
                break;
            case 13:
                Check(MissionControl.IsPaused, "Sync released the host's pause");
                if (Time.realtimeSinceStartup - started < 5.5f || !Together("cooldown")) return;
                if (Host && !Seen("requested"))
                {
                    Session.RequestResync();
                    Mark("requested");
                }
                if (!Host && Session.FullUpdates <= updates || !Together("refreshed")) return;
                Next();
                break;
            case 14:
                if (Time.realtimeSinceStartup - started < 0.5f) return;
                if (!Seen("held", index))
                {
                    Check(MissionControl.IsPaused && Session.SyncPauses == pauses + 1, "Manual pause changed");
                    Mark("held");
                }
                if (!Together("held")) return;
                if (Host) Ok(MissionControl.Resume());
                Next();
                break;
            case 15:
                if (MissionControl.IsPaused || !Terminal.Available || !Together("disconnect")) return;
                if (index == pilot)
                {
                    holdConnection = true;
                    Disconnect(Session);
                }
                Next();
                break;
            case 16:
                if (Host)
                {
                    if (Session.Count != count - 1 || Session.Pilots.Owner(2) != -1) return;
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(World.FindDrone(1).Damage(5));
                    var action = MissionControl.Extract();
                    if (!action.Succeeded && !Dialogs.Visible) action = MissionControl.Extract();
                    Check(DungeonManager.Instance.IsExiting, "Exit with missing operator " + action.Reason);
                }
                Next();
                break;
            case 17:
                if (Host && !World.IsLoaded && Session.Stage == Stage.Map && Session.AllReady &&
                    !Travel.IsMoving && Maps.SelectedShip != null)
                {
                    if (!Seen("target"))
                    {
                        var ship = Travel.Routes(false, true).Where(r => !r.Destination.HaveVisited)
                            .OrderBy(r => r.Days).First().Destination;
                        Mark("target", ship.InternalId.ToString());
                        Ok(Maps.Select(ship));
                        Ok(Travel.Visit(ship));
                    }
                    else if (player.CurrentDockedDungeon.InternalId == int.Parse(ReadMarker("target")))
                        Mark("arrived", SaveKey());
                }
                if (!Seen("arrived")) return;
                holdConnection = false;
                Next();
                break;
            case 18:
                if (Session.Count != count || !Session.AllReady || Session.Reconnecting || World.IsLoaded ||
                    Session.Stage != Stage.Map || Travel.IsMoving || Maps.SelectedShip == null ||
                    SaveKey() != ReadMarker("arrived")) return;
                if (Host || index == pilot) Check(Session.Reconnects == 1, "Unexpected connection count");
                if (!Together("manifest", SaveKey() + "/" + GlobalSettings.MissionTime.ToString("R"))) return;
                var flights = Fleet.History();
                Check(flights.Length == 2 && flights[0].Outcome == MissionOutcome.Extracted &&
                    flights[1].Kind == FlightKind.Travel && flights[1].ShipId == player.CurrentDockedDungeon.InternalId,
                    "Missing extraction or duplicate trip after reconnect");
                var visited = Maps.Systems.Single(s => s.InternalId == flights[0].SystemId);
                Check(GalaxySaveFile.Get(visited.GroupKey, "VISITED", false), "Missing system visit after reconnect");
                Check(Fleet.Note(notedDrone) == "Local " + index, "Flight recovery changed a local note");
                if (!Together("flights", FlightKey())) return;
                pauses = Session.SyncPauses;
                holdFirst = index == pilot;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 19:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady ||
                    !Together("board-again")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 20:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady ||
                    !Session.Synchronizing || !holdFirst && !MissionControl.IsPaused) return;
                if (!Together("first-frame")) return;
                holdFirst = false;
                Next();
                break;
            case 21:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || MissionControl.IsPaused ||
                    !Terminal.Available || frames < 120 || !Together("second", MissionLog.Briefing + "/" +
                    World.FindDrone(1).Health + "/" + World.FindDrone(2).Health + "/" + Session.Ship)) return;
                Check(Session.SyncPauses == pauses + 1 && !Session.Synchronizing, "First update recovery");
                Log("Recovered a stall before the first live update on the next ship");
                Log("Manual pause preserved, operator rejoined after extraction and travel, boarded " + Session.Ship);
                Finish("PASS");
                break;
        }
    }
}
