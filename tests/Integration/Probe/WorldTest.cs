using System;
using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    RoomHandle isolated;
    PowerInletHandle inlet;
    DeviceHandle terminal, gun;
    FuelAccess pump;
    DoorHandle inner, outer;
    DoorHandle[] toggleDoors;
    int salvageCount, scanner;
    int scrapBefore;
    bool sawPump;
    LootHandle firstPile, secondPile;

    void ConfigureDevices()
    {
        ShipGeneration.Configuring.Subscribe(probeMod, rules =>
        {
            rules.Size(30, 22);
            rules.LayoutSeed = 761241;
            rules.SalvageSeed = 389;
            rules.Devices(extraAirlocks: 2, powerGrids: 2, fuelAccesses: 1, terminalRatio: 0.35f, defenseChance: 1);
            Log("Configured device placement");
        });
    }

    void WorldTest()
    {
        Check(Session != null, "Disconnected in world test");
        const TerminalFeatures all = TerminalFeatures.Survey | TerminalFeatures.Defense | TerminalFeatures.ShipScan;
        var drone = World.FindDrone(3);
        switch (step)
        {
            case 7:
                var rooms = World.Rooms;
                salvageCount = World.SalvageDrones.Length;
                Log("Terminals " + Devices.Terminals.Length + " defenses " + Devices.Defenses.Length +
                    " pumps " + Array.FindAll(rooms, r => r.ItemsOfType<FuelAccess>().Length > 0).Length);
                terminal = Devices.Terminals[0];
                gun = Devices.Defenses[0];
                pump = Array.Find(rooms, r => r.ItemsOfType<FuelAccess>().Length > 0).ItemsOfType<FuelAccess>()[0];
                inlet = Array.Find(rooms, r => !r.IsBoardingVessel && r.Inlet != null).Inlet;
                inner = Array.Find(World.Doors, d => !d.IsAirlock && !d.Native.IsDead && !d.IsDisconnected && !d.IsWelded);
                outer = World.DockedAirlock;
                isolated = Array.Find(rooms, r => !r.IsBoardingVessel && r.Occupants.Length == 0 &&
                    r.Native != terminal.Room.Native && r.Native != gun.Room.Native && r.Native != pump.roomLocation &&
                    Array.TrueForAll(r.Doors, d => d.State == DoorState.Closed));
                Check(isolated != null && inner != null && outer != null, "Missing mission fixture");
                // Simulate a drone camera and room still active after switching to the map.
                if (Host)
                {
                    Views.DroneCamera.gameObject.SetActive(true);
                    Ok(isolated.SetVisible(true));
                }
                else
                {
                    Check(!inlet.SetPower(true).Succeeded && !inner.Open().Succeeded && !MissionControl.Pause().Succeeded &&
                        !drone.Damage(1).Succeeded && !isolated.Radiate("unauthorized").Succeeded, "Guest mutated world");
                }
                Next();
                break;
            case 8:
                Check(Views.Mode == CameraMode.Schematic && !Views.DroneCamera.gameObject.activeInHierarchy &&
                    !isolated.IsVisible, "Drone view leaked into the schematic");
                if (!Together("devices", isolated.Label + "/" + inner.Label + "/" + outer.Label)) return;
                if (Host)
                {
                    Ok(inlet.SetPower(true));
                    Ok(terminal.Room.SetPower(true));
                    Ok(gun.Room.SetPower(true));
                    Ok(terminal.Configure(all));
                    Ok(terminal.Connect());
                    Ok(terminal.Survey());
                    Ok(terminal.ControlDefense(gun, true));
                    Ok(isolated.Discover());
                    Ok(isolated.SetExplored(true));
                    Ok(isolated.Scan(false));
                    Ok(isolated.SetSensorOutage(true, true));
                    Ok(inner.SetPower(true));
                    Ok(inner.Open());
                    Ok(outer.SetPower(true));
                    Ok(outer.Open());
                    pump.countPropulsionFuel = 4;
                    pump.countJumpFuel = 2;
                    pump.hasBeenAccessedAtLeastOnce = true;
                    Ok(drone.Damage(7));
                    Ok(MissionControl.SetSpeed(0.75f));
                    Ok(MissionControl.SetTimer(123));
                    Ok(MissionControl.Pause());
                    Focus(3);
                    Ok(isolated.SetVisible(true));
                    drone.Native.PreRotation();
                    drone.Native.SetRotation(Quaternion.Euler(0, 0, 85));
                    drone.Native.PostRotation();
                }
                Next();
                break;
            case 9:
                if (!MissionControl.IsPaused || MissionControl.Seconds < 123 || MissionControl.Speed != 0.75f) return;
                Check(inlet.IsPowered && Array.TrueForAll(inlet.Connections, r => r.IsPowered &&
                    Array.Exists(r.Sources, s => s.Native == inlet.Native)), "Power distribution");
                Check(terminal.Powered && terminal.Connected && terminal.Features == all && gun.Armed, "Security");
                Check(isolated.IsDiscovered && isolated.IsExplored && isolated.IsScanned && isolated.Native.scannerBroken &&
                    isolated.Native.motionBroken && isolated.IsOnSchematic, "Room information");
                Check(inner.State == DoorState.Open && outer.State == DoorState.Open, "Door or airlock closed");
                Check(pump.hasBeenAccessedAtLeastOnce && pump.countJumpFuel == 2 && pump.countPropulsionFuel == 4, "Fuel");
                Check(drone.Health < drone.MaxHealth, "Drone damage");
                Check(isolated.IsVisible == Host, "Room visibility followed the wrong camera");
                Check(Mathf.Abs(Mathf.DeltaAngle(85, drone.Native.transform.eulerAngles.z)) < 0.1f &&
                    Mathf.Abs(Mathf.DeltaAngle(0, drone.Native.OverlayLabelObject.transform.eulerAngles.z)) < 0.1f,
                    "Paused position correction rotated a drone name");
                if (!Together("paused", drone.Health + "/" + MissionControl.Seconds)) return;
                // Wait for each guest to finish its checks before unpausing.
                if (Host)
                {
                    for (int i = 1; i < count; i++) if (!Seen("saw-pause", i)) return;
                }
                else Mark("saw-pause");
                Log("Paused at " + MissionControl.Seconds + ", connected terminal, armed defense and powered doors");
                if (Host)
                {
                    Focus(0);
                    Ok(MissionControl.Resume());
                    Ok(MissionControl.SetSpeed(1));
                    Ok(terminal.ControlDefense(gun, false));
                    Ok(terminal.Connect(false));
                    Ok(gun.Damage(9999));
                    Ok(drone.Disable());
                }
                Next();
                break;
            case 10:
                if (MissionControl.IsPaused || MissionControl.Seconds < 124 || !gun.Destroyed || !drone.Native.IsDead) return;
                Check(!gun.Armed && !terminal.Connected && drone.Native.IsDisabledButAlive, "Disconnect or disable");
                if (!Together("disabled")) return;
                if (Host)
                {
                    Ok(inner.Close());
                    Ok(outer.Close());
                    Ok(gun.Repair());
                    Ok(drone.Revive(23));
                    Ok(inlet.SetPower(false));
                }
                Next();
                break;
            case 11:
                if (gun.Destroyed || drone.Health != 23 || inlet.IsPowered || inner.State != DoorState.Closed ||
                    outer.State != DoorState.Closed || !Together("restored", gun.Health.ToString())) return;
                if (Host) Ok(isolated.Impact("impact", 0, 0, 0));
                Next();
                break;
            case 12:
                if (!AllObserved("vacuum", isolated.IsPunctured && isolated.IsVacuum)) return;
                if (Host)
                {
                    Ok(isolated.SealBreach(true));
                    Ok(isolated.Radiate("radiation", 0.5f));
                }
                Next();
                break;
            case 13:
                if (!AllObserved("radiation", !isolated.IsVacuum && !isolated.IsPunctured && isolated.IsContaminated &&
                    isolated.RadiationFactor == 0.5f)) return;
                if (Host)
                {
                    Ok(isolated.Decontaminate());
                    if (drone.IsSelected) Ok(World.FindDrone(1).Select());
                    Ok(drone.Remove());
                }
                Next();
                break;
            case 14:
                if (drone != null || isolated.IsContaminated || !Together("clear")) return;
                Log("Vacuum sealed, radiation cleared, gun repaired, drone disabled, revived and destroyed");
                if (Host)
                {
                    var gather = World.FindDrone(1);
                    var before = gather.Position;
                    gather.Native.MoveToPosition(pump.transform.position);
                    gather.Native.CurrentRoom = pump.roomLocation;
                    Ok(gather.Extract(pump, 2, 1));
                    gather.Native.MoveToPosition(before);
                    gather.Native.CurrentRoom = World.BoardingRoom.Native;
                    Ok(Loot.Place(gather.Room, gather.Position, out var drop));
                    Ok(gather.Gather(drop));
                    Ok(World.SpawnSalvage(isolated, true, out _));
                    var scan = DroneUpgradeFactory.CreateUpgradeInstance(DroneUpgradeType.Scanner);
                    Check(gather.Native.AddDroneUpgrade(2, scan), "Add scanner");
                    scan.CooldownTimer = 20;
                    scan.UsedThisMission = true;
                }
                Next();
                break;
            case 15:
                var firstDrone = World.FindDrone(1);
                var gear = firstDrone.Upgrade(DroneUpgradeType.Scanner);
                if (World.SalvageDrones.Length != salvageCount + 1 || firstDrone.Scrap == 0 || gear == null ||
                    firstDrone.PropulsionFuel != 2 || firstDrone.JumpFuel != 1 || pump.countJumpFuel != 1) return;
                Check(gear.UsedThisMission && gear.CooldownTimer > 15 && pump.countPropulsionFuel == 2, "Gear or fuel");
                scanner = gear.Id;
                if (!Together("salvage", scanner + "/" + firstDrone.Scrap)) return;
                if (Host)
                {
                    var move = firstDrone.Native.PullUpgrade(2);
                    Check(World.FindDrone(2).Native.AddDroneUpgrade(2, move), "Transfer scanner");
                    move.CooldownTimer = 4;
                    var dock = Array.Find(World.Doors, d => d.IsAirlock && !d.IsDocked);
                    BoardingShip.Instance.Dock(dock.Corridor);
                }
                Next();
                break;
            case 16:
                var moved = World.FindDrone(2).Upgrade(DroneUpgradeType.Scanner);
                if (moved == null || moved.Id != scanner || moved.CooldownTimer > 4 ||
                    World.FindDrone(1).Upgrade(DroneUpgradeType.Scanner) != null || BoardingShip.Instance.IsRedockingShip ||
                    World.DockedAirlock == null || outer.IsDocked) return;
                if (!Together("dock", World.DockedAirlock.Label + "/" + World.BoardingRoom.Center)) return;
                Log("Fuel, scrap and salvage matched, scanner " + scanner + " moved, redocked at " + World.DockedAirlock.Label);
                ListenForResults();
                toggleDoors = Array.ConvertAll(new[] { "d2", "d3", "d4" }, World.FindDoor);
                if (Host)
                    foreach (var door in toggleDoors)
                    {
                        Ok(door.Rooms[0].Discover());
                        Ok(door.Rooms[1].Discover());
                        if (door.Native.IsDead || door.IsWelded) Ok(door.Repair(door.MaxHealth));
                        if (door.IsDisconnected) Ok(door.Reconnect());
                        Ok(door.SetPower(true));
                        Ok(door.Label == "d3" ? door.Open() : door.Close());
                    }
                Next();
                break;
            case 17:
                if (!AllObserved("doors-ready", DoorPattern(false))) return;
                CheckCommandCoverage(toggleDoors[0]);
                if (index == 1)
                {
                    Issue("d2 d9999 d4", false);
                    Issue("d2 d3 d4");
                }
                Next();
                break;
            case 18:
                Check(denied == 0, "Guest door toggle failed");
                if (!AllObserved("toggled", results.Count == 3 && DoorPattern(true))) return;
                if (Host) Issue("toggle D2 D3 D4");
                Next();
                break;
            case 19:
                Check(denied == 0, "Host door toggle failed");
                if (!AllObserved("untoggled", results.Count == 6 && DoorPattern(false))) return;
                // The sender sees the same snapshot for both halves of this line.
                if (index == 1) Issue("d2 d3; d2 d3");
                Next();
                break;
            case 20:
                Check(denied == 0, "Chained door toggle failed");
                if (results.Count != 10 || !DoorPattern(false) || !Together("doors-restored")) return;
                var collector = World.FindDrone(1);
                scrapBefore = collector.Scrap;
                if (Host)
                {
                    ClearGeneratedEnemies();
                    var room = Array.Find(World.Rooms, r => r.Native == pump.roomLocation);
                    Ok(room.Discover());
                    Ok(room.SetExplored(true));
                    pump.Scanned();
                    var center = NavigationHelper.GetMainRoomWaypoint(room.Native).transform.position;
                    collector.Native.MoveToPosition(center);
                    collector.Native.CurrentRoom = room.Native;
                    Ok(Loot.Place(room, center, out firstPile));
                    Ok(Loot.Place(room, center + Vector3.right * 0.7f, out secondPile));
                    Log("Pump " + pump.transform.position + " scrap " + center + " room " + room.Label);
                }
                if (index == 1) Focus(1);
                Next();
                break;
            case 21:
                var unit = World.FindDrone(1);
                if (Host)
                {
                    firstPile.Native.Scanned();
                    secondPile.Native.Scanned();
                    Check(pump.HasBeenSeen() && pump.hasFuel && firstPile.CanGather && secondPile.CanGather,
                        "Expected a discovered fuel pump and two visible scrap piles");
                }
                if (Session.Pilots.Owner(1) < 0 || unit.Room?.Native != pump.roomLocation ||
                    !Together("at-pump")) return;
                if (index == 1) Issue("gather all");
                Next();
                break;
            case 22:
                var carrier = World.FindDrone(1);
                Check(denied == 0, "Gather all rejected");
                if (carrier.Native.isPumpingFuel)
                {
                    Check(pump.ActiveColor == Color.blue, "Missing pumping indicator");
                    sawPump = true;
                }
                if (!sawPump || carrier.PropulsionFuel != 4 || carrier.JumpFuel != 2 || carrier.Native.isPumpingFuel ||
                    carrier.Native.isGatheringLoot || carrier.Scrap < scrapBefore + 2) return;
                if (!Seen("gathered", index)) Check(!pump.hasFuel && results.Count == 11, "Fuel or gather command count");
                Check(pump.ActiveColor == pump.InactiveColor, "Empty pump still marked available");
                var icon = (Renderer)HarmonyLib.AccessTools.Field(typeof(RoomItem), "svOverlayObjectRenderer").GetValue(pump);
                Check(icon != null && icon.material.color == pump.InactiveColor, "Schematic still shows available fuel");
                if (!Together("gathered", carrier.Scrap.ToString())) return;
                Log("Gather all collected fuel and " + (carrier.Scrap - scrapBefore) + " scrap");
                scrapBefore = carrier.Scrap;
                if (Host) pump.countJumpFuel = 1;
                Next();
                break;
            case 23:
                if (!AllObserved("refill", pump.countJumpFuel == 1)) return;
                if (index == 1) Issue("gather all; gather 1 list");
                Next();
                break;
            case 24:
                var gathering = World.FindDrone(1);
                if (!gathering.Native.isPumpingFuel) return;
                if (Host)
                {
                    var point = NavigationHelper.GetMainRoomWaypoint(gathering.Room.Native).transform.position;
                    Ok(Loot.Place(gathering.Room, point, out firstPile));
                }
                Next();
                break;
            case 25:
                var final = World.FindDrone(1);
                Check(denied == 0, "Rejected follow-up during gather all");
                if (Host && final.Native.isPumpingFuel && !firstPile.CanGather) firstPile.Native.Scanned();
                if (final.Native.isPumpingFuel || final.JumpFuel != 3 || final.Native.isGatheringLoot) return;
                Check(final.Scrap == scrapBefore + 1, "Gather all stopped after fuel despite discovered scrap");
                if (results.Count < 13) return;
                Check(results.Count == 13 && results[12].Contains("list  " + final.Scrap + " scrap"),
                    "Follow-up ran before scrap was loaded");
                if (!Together("new-scrap", final.Scrap.ToString())) return;
                Log("Gather all collected scrap discovered during pumping");
                scrapBefore = final.Scrap;
                if (Host)
                {
                    var passage = toggleDoors[1].Corridor;
                    var position = passage.GetComponent<Collider>().bounds.center;
                    position.z = final.Position.z;
                    final.Native.MoveToPosition(position);
                    final.Native.CurrentRoom = null;
                    final.Native.CurrentCorridor = passage;
                    var side = toggleDoors[1].Rooms[0];
                    Ok(side.SetExplored(true));
                    Ok(Loot.Place(side, NavigationHelper.GetMainRoomWaypoint(side.Native).transform.position, out firstPile));
                    firstPile.Native.transform.position = position;
                    firstPile.Native.roomLocation.roomItems.Remove(firstPile.Native);
                    firstPile.Native.roomLocation = null;
                }
                Next();
                break;
            case 26:
                if (Host) firstPile.Native.Scanned();
                var pilot = World.FindDrone(1).Native;
                if (pilot.CurrentCorridor != toggleDoors[1].Corridor || !Array.Exists(DungeonManager.Instance.LootItems,
                    pile => pile != null && !pile.collected && pile.roomLocation == null && pile.CanGather()) ||
                    !Together("door-scrap")) return;
                if (index == 1) Issue("gather all");
                Next();
                break;
            case 27:
                Check(denied == 0, "Doorway gather rejected");
                if (World.FindDrone(1).Scrap != scrapBefore + 1 || !Together("collected-door-scrap")) return;
                Log("Collected doorway scrap");
                Finish("PASS");
                break;
        }
    }

    bool DoorPattern(bool reversed) => Array.TrueForAll(toggleDoors, d => d.IsPowered &&
        (d.State == DoorState.Open) == ((d.Label == "d3") != reversed));
}
