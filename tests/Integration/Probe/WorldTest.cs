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
    int salvageCount, scanner, corridorTick;
    int scrapBefore;
    bool sawPump, heardPump, heardScrap, sawTrail;
    int fuelAtStop;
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

    static ColorBlinkManager DoorFlash(Door door) => (ColorBlinkManager)HarmonyLib.AccessTools.Field(typeof(Door),
        Views.Mode == CameraMode.Drone ? "_blinkManagerDroneView" : "_blinkManager").GetValue(door);

    static ColorBlinkManager PressureFlash(Room room) => (ColorBlinkManager)HarmonyLib.AccessTools.Field(typeof(Room),
        "_blinkManagerPressureLayer").GetValue(room);
    static readonly System.Reflection.FieldInfo flashRemaining = HarmonyLib.AccessTools.Field(typeof(ColorBlinkManager),
        "timerDiscrete");

    static void CheckCorridorFlash(Corridor corridor)
    {
        var discover = HarmonyLib.AccessTools.Method(typeof(Corridor), "MarkAsDiscovered");
        var blink = HarmonyLib.AccessTools.Field(typeof(Corridor), "blinkManager");
        discover.Invoke(corridor, null);
        var flash = (ColorBlinkManager)blink.GetValue(corridor);
        var original = flash.startColor;
        // A second drone reaches the overlay partway through the initial flash.
        var fill = corridor.door.fillSVCorridor.GetComponent<Renderer>().material;
        fill.color = flash.Update(0.1f);
        Check(fill.color != original, "Corridor did not start blinking");
        discover.Invoke(corridor, null);
        Check(((ColorBlinkManager)blink.GetValue(corridor)).startColor == original,
            "Repeated discovery permanently dimmed the corridor");
    }

    void CheckRoomCommands()
    {
        var orders = new System.Collections.Generic.List<PilotInput>();
        foreach (var prefix in new[] { "c", "cl", "cle", "clea", "clear" })
        {
            orders.Clear();
            Check(OrderSyntax.Parse("flag " + prefix, Session, orders) == null && orders.Count == 1 &&
                orders[0].Command == Order.Flag && orders[0].Target == -1, "Flag shortcut " + prefix);
        }
        bool docked = false, exterior = false;
        foreach (var door in World.Doors)
        {
            if (!door.IsAirlock) continue;
            var room = Array.Find(door.Rooms, r => !r.IsBoardingVessel);
            if (room == null) continue;
            int index = Array.FindIndex(World.Doors, candidate => candidate.Native == door.Native);
            // Unexplored rooms have no command label yet. Give this parser
            // fixture a unique label without revealing the room to either side.
            string label = room.Native.LabelSimple;
            try
            {
                room.Native.LabelSimple = "r999";
                orders.Clear();
                Check(OrderSyntax.Parse("close r999", Session, orders) == null &&
                    orders.Exists(o => o.Command == Order.Close && o.Target == index), "Room cannot seal " + door.Label);
                orders.Clear();
                OrderSyntax.Parse("open r999", Session, orders);
                Check(orders.Exists(o => o.Command == Order.Open && o.Target == index) == door.IsDocked,
                    "Room opened the wrong airlock " + door.Label);
                if (door.IsDocked) docked = true;
                else exterior = true;
            }
            finally { room.Native.LabelSimple = label; }
        }
        Check(docked && exterior, "Missing docked or exterior airlock fixture");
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
                if (!Seen("known-door", index))
                {
                    inner.Corridor.onSchematic = true;
                    Authority.Set(inner.Corridor, "timeExpires", DateTime.MinValue);
                }
                if (!Together("known-door", inner.Label)) return;
                CheckRoomCommands();
                // Simulate a drone camera and room still active after switching to the map.
                if (Host)
                {
                    Views.DroneCamera.gameObject.SetActive(true);
                    Ok(isolated.SetVisible(true));
                    inner.Corridor.SetVisibleOnProximityToOverlay(null);
                    inner.Corridor.droneUIObject.MakeVisible();
                    inner.Corridor.droneUIObject.UpdateCameraView();
                }
                else
                {
                    Check(!inlet.SetPower(true).Succeeded && !inner.Open().Succeeded && !MissionControl.Pause().Succeeded &&
                        !drone.Damage(1).Succeeded && !isolated.Radiate("unauthorized").Succeeded, "Guest mutated world");
                    // Leave the door and both adjacent rooms untouched. Only
                    // the corridor light and its label need correcting.
                    corridorTick = Session.TickNumber;
                    if (simulateRelay || count == 4)
                    {
                        // Receive the initial sighting and overlay together.
                        // Returning from a drone must not show the flash twice.
                        Authority.Set(inner.Corridor, "hasBeenDiscovered", false);
                        Authority.Set(inner.Corridor, "hasOverlayBeenTriggered", false);
                        Authority.Set(inner.Corridor, "hasBlinkedFirstTimeOnSchematic", false);
                        Authority.Set(inner.Corridor, "hasBlinkedOnSchematic", false);
                    }
                    inner.Corridor.droneUIObject.Visible = false;
                    inner.Corridor.droneUIObject.UpdateCameraView();
                    Authority.Set(outer.Corridor, "isPowered", !outer.Corridor.isPowered);
                    outer.Corridor.RefreshColors();
                }
                Next();
                break;
            case 8:
                Check(Views.Mode == CameraMode.Schematic && !Views.DroneCamera.gameObject.activeInHierarchy &&
                    !isolated.IsVisible, "Drone view leaked into the schematic");
                if (!Host && Session.TickNumber <= corridorTick + 1) return;
                if (!Together("devices", isolated.Label + "/" + inner.Label + "/" + outer.Label + "/" +
                    outer.Corridor.isPowered + "/" + outer.Corridor.labelTextObject.color)) return;
                Check(inner.Corridor.hasOverlayBeenTriggered, "Lost corridor proximity discovery");
                Check(inner.Corridor.timeExpires != DateTime.MinValue, "Missing corridor discovery flash");
                if (!Host && (simulateRelay || count == 4))
                    Check(inner.Corridor.hasBlinkedOnSchematic, "Overlay discovery can replay on camera return");
                Check(inner.Corridor.droneUIObject.Visible, "Missing door markers in drone view");
                foreach (var panel in new[] { inner.Native.fillSVA, inner.Native.fillSVB })
                    Check(panel.GetComponent<Renderer>().sharedMaterial.name.StartsWith(
                        inner.Corridor.solidOutline.name, StringComparison.Ordinal), "Dotted outline on a discovered door");
                if (!Together("markers")) return;
                Focus(1);
                var palette = DungeonManager.Instance;
                Check(inner.Corridor.labelTextObject.color == (inner.Native.powered ?
                    palette.DVPoweredDoor : palette.DVUnPoweredDoor), "Schematic door color in drone view");
                Focus(0);
                CheckCorridorFlash(outer.Native.corridor);
                if (Host)
                {
                    Ok(inlet.SetPower(true));
                    Ok(terminal.Room.SetPower(true));
                    Ok(gun.Room.SetPower(true));
                    Ok(terminal.Configure(all));
                    Ok(terminal.Connect());
                    Ok(terminal.Survey());
                    Ok(terminal.ControlDefense(gun, true));
                    Ok(gun.Damage(6));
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
                    inner.Native.TakeDamage(1, DamageType.Physical, null);
                    DoorFlash(inner.Native).Update(0.07f);
                    drone.Native.PreRotation();
                    drone.Native.SetRotation(Quaternion.Euler(0, 0, 85));
                    drone.Native.PostRotation();
                }
                Next();
                break;
            case 9:
                if (!Seen("paused", index))
                {
                    if (!MissionControl.IsPaused || MissionControl.Seconds < 123 || MissionControl.Speed != 0.75f) return;
                    Check(inlet.IsPowered && Array.TrueForAll(inlet.Connections, r => r.IsPowered &&
                        Array.Exists(r.Sources, s => s.Native == inlet.Native)), "Power distribution");
                    Check(terminal.Powered && terminal.Connected && terminal.Features == all && gun.Armed, "Security");
                    var damaged = (Renderer)HarmonyLib.AccessTools.Field(typeof(RoomItem), "svOverlayObjectRenderer")
                        .GetValue(gun.Native);
                    Check(damaged != null && damaged.material.color == gun.Native.DamageColor, "Missing defense damage indicator");
                    Check(isolated.IsDiscovered && isolated.IsExplored && isolated.IsScanned && isolated.Native.scannerBroken &&
                        isolated.Native.motionBroken && isolated.IsOnSchematic, "Room information");
                    Check(inner.State == DoorState.Open && outer.State == DoorState.Open, "Door or airlock closed");
                    Check(pump.hasBeenAccessedAtLeastOnce && pump.countJumpFuel == 2 && pump.countPropulsionFuel == 4, "Fuel");
                    Check(drone.Health < drone.MaxHealth, "Drone damage");
                    Check(isolated.IsVisible == Host, "Room visibility followed the wrong camera");
                    Check(Mathf.Abs(Mathf.DeltaAngle(85, drone.Native.transform.eulerAngles.z)) < 0.1f &&
                        Mathf.Abs(Mathf.DeltaAngle(0, drone.Native.OverlayLabelObject.transform.eulerAngles.z)) < 0.1f,
                        "Paused position correction rotated a drone name");
                    var flash = DoorFlash(inner.Native);
                    Check(flash.IsActive && flash.endColor == Color.red, "Missing door damage flash");
                    if (!Host) Check(inner.Native.sliderA.GetComponent<Renderer>().material.color ==
                        Color.Lerp(flash.startColor, Color.red, 0.7f), "Door flash out of phase");
                    Mark("paused", drone.Health + "/" + MissionControl.Seconds);
                }
                if (!Together("paused", ReadMarker("paused", index))) return;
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
                if (!AllObserved("disabled", !MissionControl.IsPaused && MissionControl.Seconds >= 124 &&
                    gun.Destroyed && drone.Native.IsDead && !gun.Armed && !terminal.Connected &&
                    drone.Native.IsDisabledButAlive)) return;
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
                if (Host)
                {
                    Ok(isolated.Impact("impact", 0, 0, 0));
                    Ok(MissionControl.Pause());
                    var flash = PressureFlash(isolated.Native);
                    flashRemaining.SetValue(flash, 0f);
                    isolated.Native.SVEnvPressureStatusLayer.GetComponent<Renderer>().material.color = flash.Update(0);
                    flashRemaining.SetValue(flash, 0.065f);
                }
                Next();
                break;
            case 12:
                if (!Seen("vacuum", index))
                {
                    if (!MissionControl.IsPaused || !isolated.IsPunctured || !isolated.IsVacuum) return;
                    var flash = PressureFlash(isolated.Native);
                    Check(flash.IsActive && Mathf.Abs((float)flashRemaining.GetValue(flash) - 0.065f) < 0.001f &&
                        isolated.Native.SVEnvPressureStatusLayer.GetComponent<Renderer>().material.color ==
                        isolated.Native.DecompressedColorOff, "Missed pressure warning phase");
                }
                if (!Together("vacuum")) return;
                if (Host)
                {
                    Ok(MissionControl.Resume());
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
                if (drone != null || isolated.IsContaminated ||
                    isolated.Native.SVEnvPressureStatusLayer.GetComponent<Renderer>().enabled ||
                    isolated.Native.SVEnvRadiationStatusLayer.GetComponent<Renderer>().enabled || !Together("clear")) return;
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
                // The host can move the scanner as soon as the last guest
                // records it. Don't require it to remain on the first drone.
                if (!Seen("salvage", index))
                {
                    var firstDrone = World.FindDrone(1);
                    var gear = firstDrone.Upgrade(DroneUpgradeType.Scanner);
                    if (World.SalvageDrones.Length != salvageCount + 1 || firstDrone.Scrap == 0 || gear == null ||
                        firstDrone.PropulsionFuel != 2 || firstDrone.JumpFuel != 1 || pump.countJumpFuel != 1) return;
                    Check(gear.UsedThisMission && gear.CooldownTimer > 15 && pump.countPropulsionFuel == 2, "Gear or fuel");
                    scanner = gear.Id;
                    Mark("salvage", scanner + "/" + firstDrone.Scrap + "/" + WrecksKey());
                }
                if (!Together("salvage", ReadMarker("salvage", index))) return;
                if (Host)
                {
                    var move = World.FindDrone(1).Native.PullUpgrade(2);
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
                if (!Seen("rapid", index))
                {
                    if (index == 1)
                    {
                        Focus(1);
                        // Reproduce joining a door sound already in progress.
                        // Unity retains this seek position on the next Play.
                        Presentation.DoorSound.Board(toggleDoors[0].Native, 2f);
                    }
                    doorSounds = 0;
                }
                if (!Together("rapid")) return;
                // The sender sees the same snapshot for both halves of this line.
                if (index == 1) Issue("d2 d3; d2 d3");
                Next();
                break;
            case 20:
                Check(denied == 0, "Chained door toggle failed");
                if (results.Count != 10 || !DoorPattern(false)) return;
                Check(doorSounds == 4, "Expected four door transitions, got " + doorSounds);
                if (!AllObserved("doors-restored", index != 1 || Playing(toggleDoors[0].Native, "asRDoorOpen") &&
                    Playing(toggleDoors[1].Native, "asRDoorOpen"))) return;
                if (index == 1)
                {
                    var sound = HarmonyLib.Traverse.Create(toggleDoors[0].Native).Field("asRDoorOpen").GetValue<AudioSource>();
                    Check(sound.time < 2f, "Door replay kept the boarding offset");
                }
                Log("Matched all four door cues without a net change to the doors");
                var collector = World.FindDrone(1);
                scrapBefore = collector.Scrap;
                if (Host)
                {
                    // This leg checks navigation and pickup. Exercise drone
                    // loss separately, at a known point during pumping.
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
                Next();
                break;
            case 21:
                var unit = World.FindDrone(1);
                if (Host && !Seen("at-pump", index))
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
                var manager = DroneManager.Instance;
                sawTrail |= manager.sdLightArray.TryGetValue(carrier.Native, out var trail) && trail.Count > 0;
                Check(!carrier.Native.IsDead, "Collector lost before gathering");
                Check(denied == 0, "Gather all rejected");
                heardScrap |= index == 1 ? Playing(carrier.Native, "asRPickup") :
                    Playing(DungeonManager.Instance, "asPickup");
                if (carrier.Native.isPumpingFuel)
                {
                    Check(pump.ActiveColor == Color.blue, "Missing pumping indicator");
                    sawPump = true;
                    heardPump |= carrier.Native.fuelGatherSound.isPlaying;
                }
                if (!sawPump || carrier.PropulsionFuel != 4 || carrier.JumpFuel != 2 || carrier.Native.isPumpingFuel ||
                    carrier.Native.isGatheringLoot || carrier.Scrap < scrapBefore + 2) return;
                if (!Seen("gathered", index))
                {
                    Check(!pump.hasFuel && results.Count == 11, "Fuel or gather command count");
                    Check(heardPump == (index == 1) && !carrier.Native.fuelGatherSound.isPlaying, "Fuel loop or camera");
                    Check(heardScrap, "No scrap pickup sound in " + Views.Mode);
                    if (manager.EnableStaleData && index == 1) Check(sawTrail, "No light trail during automatic movement");
                }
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
                // The pilot may have already collected the pile while our
                // previous update was waiting for the last observer.
                if (Host && !Seen("door-scrap", index)) firstPile.Native.Scanned();
                var pilot = World.FindDrone(1).Native;
                if (!AllObserved("door-scrap", pilot.CurrentCorridor == toggleDoors[1].Corridor &&
                    Array.Exists(DungeonManager.Instance.LootItems,
                        pile => pile != null && !pile.collected && pile.roomLocation == null && pile.CanGather()))) return;
                if (index == 1) Issue("gather all");
                Next();
                break;
            case 27:
                Check(denied == 0, "Doorway gather rejected");
                if (World.FindDrone(1).Scrap != scrapBefore + 1 || !Together("collected-door-scrap")) return;
                Log("Collected doorway scrap");
                if (Host)
                {
                    var worker = World.FindDrone(1).Native;
                    worker.MoveToPosition(NavigationHelper.GetMainRoomWaypoint(pump.roomLocation).transform.position);
                    worker.CurrentCorridor = null;
                    worker.CurrentRoom = pump.roomLocation;
                    pump.countPropulsionFuel = 10;
                    pump.ActiveColor = Color.green;
                    pump.SetActive();
                }
                Next();
                break;
            case 28:
                if (!AllObserved("fuel-left", pump.ActiveColor == Color.green && pump.countPropulsionFuel == 10 &&
                    World.FindDrone(1).Native.CurrentRoom == pump.roomLocation)) return;
                if (index == 1) Issue("gather 1 all; gather 1 list");
                Next();
                break;
            case 29:
                var approaching = World.FindDrone(1);
                if (!AllObserved("heading-to-fuel", approaching.Native.isGatheringLoot &&
                    !approaching.Native.IsUnderPlayerControl && !approaching.Native.isPumpingFuel)) return;
                if (index == 1) buttons = 4;
                Next();
                break;
            case 30:
                var manual = World.FindDrone(1);
                if (!AllObserved("manual-gather", manual.Native.IsUnderPlayerControl)) return;
                buttons = 0;
                Next();
                break;
            case 31:
                if (Time.realtimeSinceStartup - started < 0.4f) return;
                if (!Seen("manual-cancelled", index))
                {
                    var idle = World.FindDrone(1);
                    var gatherer = idle.Upgrade(DroneUpgradeType.Gatherer);
                    Check(!idle.Native.isPumpingFuel && !idle.Native.isGatheringLoot && PendingOrders(idle) == 0 &&
                        !(bool)HarmonyLib.AccessTools.Field(typeof(GathererUpgrade), "isNavigatingToFuelPump").GetValue(gatherer) &&
                        pump.countPropulsionFuel == 10 && results.Count == 15, "Manual override left a pending gather");
                }
                if (!Together("manual-cancelled")) return;
                Log("Manual control cancelled the fuel approach and queued follow-up");
                if (index == 1) Issue("gather 1 all; gather 1 list");
                Next();
                break;
            case 32:
                if (!AllObserved("pumping-before-stop", World.FindDrone(1).Native.isPumpingFuel)) return;
                if (index == 1) Issue("stop 1");
                Next();
                break;
            case 33:
                if (!Seen("stopped", index))
                {
                    var stopped = World.FindDrone(1);
                    if (stopped.Native.isPumpingFuel || stopped.Native.isGatheringLoot || pump.ActiveColor != Color.green ||
                        stopped.Native.fuelGatherSound.isPlaying) return;
                    Check(pump.hasFuel && results.Count == 17 && denied == 0, "Stop lost fuel or ran cancelled orders");
                    Mark("stopped", pump.countPropulsionFuel.ToString());
                }
                if (!Together("stopped", ReadMarker("stopped", index))) return;
                if (index == 1) Issue("gather 1 all; gather 1 list");
                Next();
                break;
            case 34:
                if (!AllObserved("pumping-before-loss", World.FindDrone(1).Native.isPumpingFuel)) return;
                if (Host) Ok(World.FindDrone(1).Disable());
                Next();
                break;
            case 35:
                var wreck = World.FindDrone(1);
                if (!wreck.Native.IsDead || wreck.Native.isPumpingFuel || wreck.Native.isGatheringLoot ||
                    wreck.Native.fuelGatherSound.isPlaying || pump.ActiveColor != Color.green ||
                    !Together("disabled-pump", pump.countPropulsionFuel.ToString())) return;
                fuelAtStop = pump.countPropulsionFuel;
                if (Views.Mode != CameraMode.Schematic) Focus(0);
                Next();
                break;
            case 36:
                if (Time.realtimeSinceStartup - started < 1.5f) return;
                Check(fuelAtStop > 0 && pump.countPropulsionFuel == fuelAtStop && results.Count == 18 &&
                    denied == 0 && PendingOrders(World.FindDrone(1)) == 0, "Disabled collector kept running");
                foreach (var door in toggleDoors)
                {
                    var label = door.Corridor.labelTextObject;
                    Check(label.enabled && label.color == door.Native.SchematicViewColor,
                        "Inconsistent schematic label after toggling " + door.Label + " active=" + label.enabled +
                        " color=" + label.color + " expected=" + door.Native.SchematicViewColor);
                }
                if (!Together("door-colors", string.Join("/", Array.ConvertAll(toggleDoors, d =>
                    d.Corridor.labelTextObject.color.ToString())))) return;
                Log("Stop and disable cleared the pump, motor and pending orders without draining the remaining fuel");
                // Restore an old discovery as on a fresh replica. The native
                // schematic setter would normally start a new five-second window.
                Check(inner.Corridor.timeExpires < DateTime.Now, "Door discovery still recent");
                if (!Host)
                {
                    inner.Corridor.onSchematic = false;
                    HarmonyLib.AccessTools.Field(typeof(Corridor), "shownAtLastOnce").SetValue(inner.Corridor, false);
                    Authority.Set(inner.Corridor, "hasOverlayBeenTriggered", false);
                    Authority.Set(inner.Corridor, "hasBeenDiscovered", false);
                    Authority.Set(inner.Corridor, "timeExpires", DateTime.MinValue);
                }
                Next();
                break;
            case 37:
                var restored = inner.Corridor;
                if (!restored.hasBeenDiscovered || !restored.onSchematic || !restored.hasOverlayBeenTriggered) return;
                var discovery = (ColorBlinkManager)HarmonyLib.AccessTools.Field(typeof(Corridor), "blinkManager").GetValue(restored);
                Check(restored.timeExpires < DateTime.Now && discovery?.IsActive != true,
                    "Replayed an expired corridor discovery");
                if (!Together("old-door", restored.door.fillSVCorridor.GetComponent<Renderer>().material.color.ToString())) return;
                Finish("PASS");
                break;
        }
    }

    bool DoorPattern(bool reversed) => Array.TrueForAll(toggleDoors, d => d.IsPowered &&
        (d.State == DoorState.Open) == ((d.Label == "d3") != reversed));
}
