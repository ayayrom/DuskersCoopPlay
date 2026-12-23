using System;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    readonly List<string> results = new List<string>();
    RoomHandle entry;
    DoorHandle bay;
    int denied;
    bool sawRoute;

    static void Issue(string line, bool send = true)
    {
        var result = Terminal.Execute(line);
        Log("Console " + line + " -> " + result.Reason);
        Check(result.Status == ActionStatus.Cancelled && (result.Reason == "Order sent to host." ||
            result.Reason == "Order queued.") == send, "Unexpected console result " + result.Status + " " + result.Reason);
    }

    static BaseDroneUpgrade Install(Drone drone, int slot, DroneUpgradeType type)
    {
        var gear = DroneUpgradeFactory.CreateUpgradeInstance(type);
        Check(gear != null && drone.AddDroneUpgrade(slot, gear), "Install " + type);
        return gear;
    }

    void ListenForResults()
    {
        Session.Notification += value =>
        {
            if (value.Kind != EventKind.CommandResult) return;
            Log("Reply " + value.Message);
            if (value.Position == 1 || value.Message.StartsWith("Another pilot")) denied++;
            else results.Add(value.Message);
        };
    }

    void TerminalTest()
    {
        Check(Session != null, "Terminal disconnected");
        var one = World.FindDrone(1);
        var two = World.FindDrone(2);
        var three = World.FindDrone(3);
        var pilot = index == 1;
        if (frames == 360)
            Log("Console step " + step + " drone 1 " + one.MovementState + " room " + one.Room?.Label +
                " position " + one.Position + " generator " + one.Upgrade(DroneUpgradeType.Generator)?.IsActivated +
                " power " + entry?.Inlet?.IsPowered + " scrap " + one.Scrap + " tow " + two.TowTarget?.TowId);
        switch (step)
        {
            case 7:
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                ListenForResults();
                bay = World.DockedAirlock;
                entry = Array.Find(bay.Rooms, r => !r.IsBoardingVessel);
                Check(entry != null, "No entry room");
                if (Host)
                {
                    GameSaveFile.Save("WS_DIS_GEN", true); // Skip the first-time generator disconnect tip.
                    Ok(entry.Discover());
                    Ok(bay.SetPower(true));
                    Install(two.Native, 1, DroneUpgradeType.BruteTurret);
                    Install(two.Native, 2, DroneUpgradeType.Tow);
                    Install(three.Native, 2, DroneUpgradeType.Scanner);
                    Install(one.Native, 2, DroneUpgradeType.Generator);
                    Focus(1);
                }
                Next();
                break;
            case 8:
                if (Session.Pilots.Owner(1) != 0 || !entry.IsDiscovered || two.Upgrade(DroneUpgradeType.Tow) == null) return;
                if (!Together("target", entry.Label)) return;
                if (pilot)
                {
                    Issue("damage 1", false);
                    Issue("navigate 1 " + entry.Label);
                }
                Next();
                break;
            case 9:
                if (pilot && denied == 0 || !Together("denied")) return;
                Check(one.Room.IsBoardingVessel && !one.Native.isMoving, "Spectator navigated");
                if (Host) Focus(0);
                Next();
                break;
            case 10:
                if (Session.Pilots.Owner(1) >= 0 || !Together("unlocked")) return;
                if (pilot) Issue("open " + bay.Label);
                Next();
                break;
            case 11:
                if (bay.State != DoorState.Open || results.Count < 1 || !Together("open")) return;
                if (pilot) Issue("navigate 1 " + entry.Label);
                Next();
                break;
            case 12:
                if (results.Count < 2) return;
                if (Host ? one.MovementState != "Idle" : Motion.IsNavigating(1)) sawRoute = true;
                if (one.Room?.Native != entry.Native || one.Native.isMoving || !Together("arrived")) return;
                Check(sawRoute, "No automatic route");
                Check(entry.Inlet != null, "No generator inlet");
                if (pilot) Issue("generator 1 on");
                Next();
                break;
            case 13:
                if (!entry.Inlet.IsPowered || !one.Upgrade(DroneUpgradeType.Generator).IsActivated || results.Count < 3 ||
                    !Together("power")) return;
                if (pilot) Issue("generator 1 off");
                Next();
                break;
            case 14:
                if (entry.Inlet.IsPowered || results.Count < 4 || !Together("unpowered")) return;
                if (Host)
                {
                    Ok(entry.SetExplored(true));
                    Ok(Loot.Place(entry, one.Position, out _));
                }
                Next();
                break;
            case 15:
                if (!Array.Exists(Loot.All, l => l.Room?.Native == entry.Native &&
                    Vector3.Distance(l.Position, one.Position) < 0.7f) || !Together("pile")) return;
                if (pilot) Issue("gather 1");
                Next();
                break;
            case 16:
                if (one.Scrap != 1 || results.Count < 5 || !Together("scrap")) return;
                if (Host) Issue("turret 2 on");
                Next();
                break;
            case 17:
                if (!two.TurretArmed || results.Count < 6 || !Together("turret")) return;
                if (index == Math.Min(count - 1, 2)) Issue("turret 2 off");
                Next();
                break;
            case 18:
                if (two.TurretArmed || results.Count < 7 || !Together("disarm")) return;
                if (Host)
                {
                    three.Native.MoveToPosition(two.Position + Vector3.up * 0.85f);
                    three.Native.CurrentRoom = two.Native.CurrentRoom;
                    Ok(three.Disable());
                }
                Next();
                break;
            case 19:
                if (!three.Native.IsDead || !Together("victim")) return;
                if (pilot) Issue("tow 2 3");
                Next();
                break;
            case 20:
                if (two.TowTarget != (ITowItem)three.Native || !three.Native.IsBeingTowed || results.Count < 8 ||
                    !Together("attached")) return;
                if (pilot) Issue("tow 2 off");
                Next();
                break;
            case 21:
                if (two.TowTarget != null || three.Native.IsBeingTowed || results.Count < 9 || !Together("released")) return;
                if (Host) two.Native.RemoveDroneUpgrade(1, false);
                Next();
                break;
            case 22:
                if (two.Native.Upgrades[1] != null || !Together("freed")) return;
                if (pilot) Issue("loot 2 scan 3");
                Next();
                break;
            case 23:
                if (two.Upgrade(DroneUpgradeType.Scanner) == null || results.Count < 10 || !Together("looted")) return;
                if (pilot) Issue("swap 2 2 3 3");
                Next();
                break;
            case 24:
                if (three.Upgrade(DroneUpgradeType.Scanner) == null || results.Count < 11 || !Together("swap")) return;
                if (pilot) Issue("stop 1");
                Next();
                break;
            case 25:
                if (results.Count < 12 || !Together("stopped")) return;
                if (index == count - 1) Issue("close " + bay.Label);
                Next();
                break;
            case 26:
                if (results.Count < 13 || bay.State != DoorState.Closed || !Together("bay-closed")) return;
                inner = Array.Find(entry.Doors, door => !door.IsAirlock && door.State == DoorState.Closed &&
                    !door.IsWelded && !door.Native.IsDead && !door.IsDisconnected);
                if (Host) Ok(inner.SetPower(true));
                Next();
                break;
            case 27:
                if (!inner.IsPowered || !Together("powered-door", inner.Label)) return;
                if (pilot) Issue(inner.Label);
                Next();
                break;
            case 28:
                if (results.Count < 14 || inner.State != DoorState.Open || !Together("door-open")) return;
                if (pilot) Issue("nav 1 " + inner.Label);
                Next();
                break;
            case 29:
                if (results.Count < 15 || !(Host ? one.MovementState != "Idle" : Motion.IsNavigating(1)) ||
                    !Together("en-route")) return;
                if (pilot) Issue("stop 1");
                Next();
                break;
            case 30:
                if (results.Count < 16 || (Host ? one.MovementState != "Idle" : Motion.IsNavigating(1)) ||
                    !Together("results", string.Join("|", results.ToArray()))) return;
                Check(one.Room?.Native == entry.Native && results.Count == 16 && denied == (pilot ? 1 : 0),
                    "Unexpected stop or result count " + results.Count + "/" + denied);
                Log("16 shared console results, interrupted route and exactly one private rejection");
                Finish("PASS");
                break;
        }
    }
}
