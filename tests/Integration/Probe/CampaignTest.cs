using System;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int trip = 1;
    int priorScrap, priorFuel, oldShip;
    string capturedReport;
    bool SyncTrip(string tag, string state = "") => Together(tag + trip, state);

    void CampaignTest()
    {
        Check(Session != null, "Disconnected during campaign");
        if (Departure.Summary != null) capturedReport = Departure.Summary;
        var player = GlobalSettings.GameState?.ThePlayer;
        switch (step)
        {
            case 4:
                if (!Together("start")) return;
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Reserve, 30));
                    Member(2).DroneName = "Wayfarer";
                }
                Next();
                break;
            case 5:
                if (Travel.IsMoving || !Session.AllReady || Maps.SelectedShip == null ||
                    Member(2)?.DroneName != "Wayfarer" || Cargo.Get(Supply.Reserve) < 1 ||
                    Maps.SelectedShip != player.CurrentDockedDungeon || Maps.SelectedShip.InternalId == oldShip) return;
                if (!SyncTrip("before", SaveKey())) return;
                oldShip = Maps.SelectedShip.InternalId;
                priorScrap = Cargo.Get(Supply.Scrap);
                priorFuel = Cargo.Get(Supply.Jump);
                capturedReport = null;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 6:
                if (Session.Stage != Stage.Boarding || !Boarding.Preparing || !Session.AllReady ||
                    !SyncTrip("boarding")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 7:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || frames < 100 ||
                    MissionControl.IsPaused || Controls.Focus != InputLayer.Mission) return;
                if (!Host) Check(!MissionControl.Extract().Succeeded, "Guest extraction");
                Check(!string.IsNullOrEmpty(MissionLog.Briefing), "Ship log missing");
                if (!SyncTrip("mission", World.Rooms.Length + "/" + World.Doors.Length + "/" + MissionLog.Briefing)) return;
                if (Host)
                {
                    var drone = World.FindDrone(1);
                    Ok(Loot.Place(drone.Room, drone.Position, out var drop));
                    Ok(drone.Room.SetExplored(true));
                    Ok(drone.Gather(drop));
                    ((GathererUpgrade)drone.Upgrade(DroneUpgradeType.Gatherer)).jumpFuel = 1;
                    Ok(World.FindDrone(2).Damage(3));
                    if (trip == 2)
                    {
                        var victim = World.FindDrone(3).Native;
                        var room = World.Rooms.First(r => !r.Native.boardingVessel);
                        victim.MoveToPosition(room.Center);
                        victim.CurrentRoom = room.Native;
                        Ok(World.FindDrone(3).Disable());
                    }
                }
                Next();
                break;
            case 8:
                var carrier = World.FindDrone(1);
                if (carrier.Scrap != 1 || carrier.JumpFuel != 1 || trip == 2 && !World.FindDrone(3).Native.IsDead ||
                    Time.realtimeSinceStartup - started < 0.45f) return;
                if (!SyncTrip("recovered", World.FindDrone(2).Health.ToString())) return;
                if (Host)
                {
                    var action = MissionControl.Extract();
                    if (!action.Succeeded && !Dialogs.Visible) action = MissionControl.Extract();
                    if (Dialogs.Visible && trip == 2)
                        AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                            .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                    Check(DungeonManager.Instance.IsExiting, "Host exit failed " + action.Reason);
                }
                Next();
                break;
            case 9:
                if (World.IsLoaded || !Session.AllReady || Session.Stage != Stage.Map ||
                    Maps.SelectedShip == null || frames < 100) return;
                var summary = MissionControl.Last;
                Check(summary != null && summary.Outcome == MissionOutcome.Extracted, "No results");
                Check(capturedReport != null && capturedReport.Length > 30, "Missing native report");
                Check(Cargo.Get(Supply.Scrap) == priorScrap + 1 && Cargo.Get(Supply.Jump) == priorFuel + 1,
                    "Incorrect delivery " + Balances());
                Check(Fleet.Members.Length == (trip < 2 ? 3 : 2), "Casualty count " + Fleet.Members.Length);
                Check(summary.ScrapCollected == 1 && summary.JumpCollected == 1, "Collection results");
                if (!SyncTrip("after", capturedReport + "/" + string.Join(",", summary.Changes) + "/" +
                    string.Join(",", summary.StrandedDroneIds.Select(id => id.ToString()).ToArray()) + "/" + SaveKey())) return;
                Log("Matched mission " + trip + " report, survivors " + Fleet.Members.Length + ", " + Balances());
                Next();
                break;
            case 10:
                if (scenario == "ending" && trip == 3)
                {
                    Next();
                    return;
                }
                if (trip == 3)
                {
                    if (Together("finish")) Finish("PASS");
                    return;
                }
                if (Host)
                {
                    var target = Travel.Routes(false, true).Where(x => !x.Destination.HaveVisited)
                        .OrderBy(x => x.Days).First().Destination;
                    Ok(Maps.Select(target));
                    Ok(Travel.Visit(target));
                }
                trip++;
                step = 4;
                Next();
                break;
        }
    }
}
