using System;
using System.Collections.Generic;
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

    readonly HashSet<int> searched = new HashSet<int>();
    readonly HashSet<int> exhausted = new HashSet<int>();
    StarSystemInfo outbound;
    int departingGalaxy;

    // A small galaxy can contain fewer than ten unvisited, boardable derelicts.
    // Fly to a gate using the same navigation and travel costs as the first crossing.
    void LeaveGalaxy()
    {
        if (Maps.Galaxy.InternalID != departingGalaxy)
        {
            outbound = null;
            searched.Clear();
            return;
        }
        if (Maps.View == GalaxyMapState.StarSystems)
        {
            if (Maps.CurrentSystem.InternalId == outbound.InternalId) Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            else Ok(Travel.Jump(outbound));
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || Maps.Locations.Length == 0) return;
        var gate = Maps.Locations.First(d => d.DungeonType == DungeonTypeEnum.Stargate);
        if (GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon != gate) Ok(Travel.Visit(gate));
        else Ok(Travel.RequestGate());
    }

    // Exercise normal procedural ships after leaving the starting galaxy.
    // Keep the game's original generation settings and travel costs.
    bool AtDerelict()
    {
        string key = "destination" + trip;
        if (Travel.IsMoving || !Session.AllReady || Maps.CurrentSystem == null || Maps.Galaxy == null ||
            Maps.Universe.IsJumpingToGalaxy) return false;
        if (Maps.Universe.IsInTravelMode)
        {
            if (Maps.View == GalaxyMapState.Universe && Together("crossing" + Maps.Galaxy.InternalID) && Host)
            {
                Log("Continuing expedition through gate after " + (trip - 1) + " derelicts");
                GalaxyMapManager.Instance.ExternalConfirmJump();
                Maps.Universe.BeginJumpToGalaxy(Maps.CurrentSystem);
                Maps.Universe.EndTravelMode();
            }
            return false;
        }
        if (Seen(key)) return Maps.SelectedShip?.InternalId == int.Parse(ReadMarker(key));
        if (!Host) return false;
        if (outbound != null) { LeaveGalaxy(); return false; }
        if (Maps.View == GalaxyMapState.StarSystems)
        {
            if (!searched.Contains(Maps.CurrentSystem.InternalId)) Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            else
            {
                var routes = Travel.Routes(true, true).OrderBy(r => r.Days).ToArray();
                var next = routes.FirstOrDefault(r => !searched.Contains(r.System.InternalId) && !r.System.IsNursery);
                if (next != null) Ok(Travel.Jump(next.System));
                else
                {
                    departingGalaxy = Maps.Galaxy.InternalID;
                    exhausted.Add(departingGalaxy);
                    outbound = new[] { Maps.CurrentSystem }.Concat(routes.Select(r => r.System))
                        .FirstOrDefault(s => Maps.GateDestination(s) is UniverseNode other && !exhausted.Contains(other.InternalID));
                    Check(outbound != null, "No reachable system or unexplored gate for derelict " + trip);
                }
            }
            return false;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || Maps.Locations.Length == 0) return false;
        var target = Travel.Routes(false, true).Where(r => !r.Destination.IsDesignedShip &&
            r.Destination.DungeonType == DungeonTypeEnum.Derelict &&
            Derelicts.Inspect(r.Destination) is ShipReport report && !report.Visited && report.HasEquipment)
            .OrderByDescending(r => r.Destination.InfestationTypeCountValue).ThenBy(r => r.Days).FirstOrDefault();
        if (target == null)
        {
            searched.Add(Maps.CurrentSystem.InternalId);
            Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
        }
        else
        {
            Mark(key, target.Destination.InternalId.ToString());
            Ok(Maps.Select(target.Destination));
            Ok(Travel.Visit(target.Destination));
        }
        return false;
    }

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
                    Ok(Cargo.Set(Supply.Reserve, scenario == "expedition" ? 100 : 30));
                    Member(2).DroneName = "Wayfarer";
                }
                Next();
                break;
            case 5:
                if (scenario == "expedition" && !AtDerelict()) return;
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
                if (scenario == "expedition")
                {
                    Check(!player.CurrentDockedDungeon.IsDesignedShip && !player.CurrentStarSystem.IsNursery,
                        "Expected a normal generated derelict");
                    var nursery = UniverseSaveFile.GetAllGroups("OBJN_", "P", "SYS_NURSERY")
                        .Select(key => UniverseSaveFile.Get(key, "EPIDX", -1)).OrderBy(n => n).ToArray();
                    Check(nursery.Length > 0 && nursery.SequenceEqual(Enumerable.Range(0, nursery.Length)),
                        "Invalid starting ship order after travelling");
                    Log("Boarded " + Session.Ship + " with " + World.Rooms.Length + " rooms, " +
                        World.Doors.Length + " doors, " + Enemies.All.Length + " enemies");
                }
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
                if (trip == (Environment.GetEnvironmentVariable("COOP_TEN") == "1" ? 10 : 3))
                {
                    if (Together("finish")) Finish("PASS");
                    return;
                }
                if (Host && scenario != "expedition")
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
