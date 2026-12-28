using System;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    int overloadCharges;

    bool UpgradeScenario => scenario == "legacy" || scenario == "security" || scenario == "abilities" || scenario == "solder" || scenario == "decontaminate" ||
        scenario == "overload" || scenario == "transport";

    // The 1.205 game has the factory branches and ability classes but omits
    // these definitions. Supply test values only in the isolated legacy probe.
    static void AddTestDefinition(DroneUpgradeType type, DroneUpgradeType template)
    {
        var definitions = (List<DroneUpgradeDefinition>)AccessTools.Field(typeof(DroneUpgradeFactory),
            "_upgradeDefinitions").GetValue(null);
        if (definitions.Exists(d => d.Type == type)) return;
        var original = definitions.Find(d => d.Type == template);
        var test = (DroneUpgradeDefinition)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(original, null);
        AccessTools.Property(typeof(DroneUpgradeDefinition), "Type").SetValue(test, type, null);
        AccessTools.Property(typeof(DroneUpgradeDefinition), "Name").SetValue(test, type.ToString(), null);
        definitions.Add(test);
    }

    bool InstallShipSystems()
    {
        if (scenario == "legacy")
        {
            AddTestDefinition(DroneUpgradeType.Repair, DroneUpgradeType.Scanner);
            AddTestDefinition(DroneUpgradeType.SwarmTurret, DroneUpgradeType.BruteTurret);
            return true;
        }
        if (scenario == "security") return true;
        var types = scenario == "abilities" ? new[] { ShipUpgradeType.RemotePower, ShipUpgradeType.PowerManager } :
            new[] { scenario == "solder" ? ShipUpgradeType.PermSolder :
                scenario == "decontaminate" ? ShipUpgradeType.PermDecontaminate :
                scenario == "transport" ? ShipUpgradeType.Transporter : ShipUpgradeType.PermOverload };
        foreach (var type in types)
        {
            if (Host && !ShipSystems.Working(type)) Ok(ShipSystems.Grant(type, true));
            if (!ShipSystems.Working(type)) return false;
        }
        return true;
    }

    void InvalidOrders()
    {
        // Exercise every order at the guest/host boundary with a forbidden
        // sender or missing drone. Only the sender should see the rejections.
        var controls = AccessTools.Field(typeof(GameSync), "controls").GetValue(Sync);
        var queue = (Queue<PilotInput>)AccessTools.Field(typeof(GuestControls), "orders").GetValue(controls);
        for (var order = Order.Navigate; order <= Order.Flag; order++)
        {
            var input = new PilotInput { Command = order, Ship = Session.Ship, Route = new int[0] };
            input.OrderDrone = input.NeedsDrone ? 0 : 1;
            queue.Enqueue(input);
        }
    }

    static void Fit(int number, params DroneUpgradeType[] types)
    {
        var carrier = World.FindDrone(number).Native;
        for (int i = 0; i < types.Length; i++)
        {
            if (carrier.Upgrades[i] != null) carrier.RemoveDroneUpgrade(i, false);
            Install(carrier, i, types[i]);
        }
    }

    readonly List<string> abilities = new List<string>();
    int tested;
    bool heardInterface, heardTeleport, heardDock, heardPry, heardTransport, heardDestruct;
    static int explosions;
    float pausedFuse;

    [HarmonyPatch(typeof(Drone), "SelfDestruct")]
    static class Detonation
    {
        static void Prefix() => explosions++;
    }
    RoomHandle gridRoom;
    string repairTarget;
    void UpgradeOrders()
    {
        switch (step)
        {
            case 7:
                if (!Terminal.Available) return;
                ListenForResults();
                if (scenario == "security")
                    PresentationEvents.Playing.Subscribe(probeMod, sound =>
                    {
                        if (!sound.IsCancelled && sound.Sound == GameAudio.SoundEnum.TerminalOn) heardInterface = true;
                        if (!sound.IsCancelled && (sound.Sound == GameAudio.SoundEnum.Docking1 ||
                            sound.Sound == GameAudio.SoundEnum.Docking2)) heardDock = true;
                    });
                if (Host)
                {
                    // These orders move drones into arbitrary rooms. Keep a
                    // generated enemy from killing a test operator mid-order.
                    if (scenario == "security" || scenario == "abilities")
                        ClearGeneratedEnemies();
                    foreach (var room in World.Rooms)
                    {
                        if (room.IsBoardingVessel) continue;
                        Ok(room.Discover());
                        Ok(room.SetExplored(true));
                        if (room.Inlet != null) Ok(room.Scan(false));
                    }
                    if (scenario == "legacy")
                    {
                        Fit(1, DroneUpgradeType.Repair, DroneUpgradeType.Scanner, DroneUpgradeType.Generator);
                        Fit(2, DroneUpgradeType.SwarmTurret);
                        foreach (var type in new[] { DroneUpgradeType.Scanner, DroneUpgradeType.Generator })
                            World.FindDrone(1).Upgrade(type).OverrideBrokenState(BrokenStateEnum.ErrorsDetected);
                    }
                    if (scenario == "security")
                    {
                        Fit(1, DroneUpgradeType.Interface);
                        Fit(2, DroneUpgradeType.Pry);
                        Fit(3, DroneUpgradeType.Tow);
                        // Unnumbered 'interface' needs exactly one provider in schematic view.
                        foreach (var d in World.Drones)
                            if (d.Number != 1)
                                for (int i = 0; i < d.Native.Upgrades.Count; i++)
                                    if (d.Native.Upgrades[i] is InterfaceUpgrade) d.Native.RemoveDroneUpgrade(i, false);
                        // Outside the 1.2-unit latch range the native search
                        // must find the named upgrade and drive to it first.
                        PlaceHardware(World.FindDrone(3).Native, 1.8f);
                    }
                    if (scenario == "abilities")
                    {
                        Fit(1, DroneUpgradeType.AreaSensor, DroneUpgradeType.StealthField, DroneUpgradeType.Shield);
                        var shield = (ShieldUpgrade)World.FindDrone(1).Upgrade(DroneUpgradeType.Shield);
                        shield.AppliedModifications |= ModificationStorageIdEnum.ShieldRecharge;
                        shield.OverrideCurrentHitpoints(shield.TotalHitpoints);
                        Fit(2, DroneUpgradeType.Sonic, DroneUpgradeType.Teleporter, DroneUpgradeType.Scanner);
                        Fit(3, DroneUpgradeType.Pry, DroneUpgradeType.Trap);
                    }
                }
                Next();
                break;
            case 8:
                if (Array.Exists(World.Rooms, r => !r.IsBoardingVessel && !r.IsExplored)) return;
                entry = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Inlet != null);
                inner = Array.Find(World.Doors, d => !d.IsAirlock && !d.Native.IsDead && !d.IsWelded && d.State == DoorState.Closed);
                isolated = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Occupants.Length == 0 &&
                    Array.TrueForAll(r.Doors, d => d.State == DoorState.Closed));
                if (!Together("identified", entry.Label + "/" + inner.Label + "/" + isolated.Label)) return;
                if (scenario == "abilities")
                {
                    gridRoom = Array.Find(World.Rooms, r => r.Inlet == null && !r.IsBoardingVessel &&
                        entry.Inlet.Native.rooms.Contains(r.Native) &&
                        Array.Exists(r.PossibleSources, source => source.Native == entry.Inlet.Native));
                    Check(gridRoom != null, "No reroutable room");
                    if (!Together("grid", gridRoom.Label)) return;
                    if (index == 1) InvalidOrders();
                    abilities.AddRange(new[] { "motion 1 on", "motion 1 off", "shield 1 on", "shield 1 off",
                        "stealth 1 on", "stealth 1 off", "sonic 2 on", "sonic 2 off", "remote",
                        "remote " + entry.Label + " on", "reroute " + entry.Label + " status",
                        "reroute " + entry.Label + " -" + gridRoom.Label, "reroute " + entry.Label + " +" + gridRoom.Label,
                        "remote " + entry.Label + " off", "teleport 2 " + isolated.Label, "scan 2",
                        "trap 3 drop", "pickup 3 all", "destruct 3 t60 confirm", "destruct 3" });
                }
                else if (scenario == "legacy")
                {
                    var mechanic = World.FindDrone(1);
                    var scanner = mechanic.Upgrade(DroneUpgradeType.Scanner);
                    if (mechanic.Upgrade(DroneUpgradeType.Repair) == null || scanner == null ||
                        mechanic.RepairTargets.Length < 2 || World.FindDrone(2).Upgrade(DroneUpgradeType.SwarmTurret) == null) return;
                    repairTarget = scanner.RepairId;
                    if (!Together("repair", repairTarget)) return;
                    abilities.AddRange(new[] { "repair 1", "repair 1 " + repairTarget, "turret 2 on", "turret 2 off", "repair 1 all" });
                }
                else if (scenario == "security")
                {
                    terminal = Devices.Terminals[0];
                    gun = Array.Find(Devices.Defenses, d => d.Room.Native != terminal.Room.Native &&
                        d.Room.Native != inner.Rooms[0].Native);
                    outer = Array.Find(World.Doors, d => d.IsAirlock && !d.IsDocked);
                    var hardware = DungeonManager.Instance.ShipUpgrades.Find(u => u != null &&
                        u.roomLocation == World.BoardingRoom.Native && u.ThisUpgrade?.UpgradeType == ShipUpgradeType.RemotePower);
                    if (hardware == null || !hardware.CanBeTowed || World.FindDrone(1).Upgrade(DroneUpgradeType.Interface) == null ||
                        Array.Exists(World.Drones, d => d.Number != 1 && d.Upgrade(DroneUpgradeType.Interface) != null)) return;
                    var abbreviated = new List<PilotInput>();
                    string towError = OrderSyntax.Parse("tow 3 Remote P", Session, abbreviated);
                    Check(towError == null &&
                        abbreviated.Count == 1 && abbreviated[0].Command == Order.TowEquipment &&
                        abbreviated[0].Target == hardware.ThisUpgrade.Id,
                        "Abbreviated equipment tow ID " + hardware.TowId + " " + towError);
                    if (Host)
                    {
                        Ok(terminal.Room.SetPower(true));
                        Ok(terminal.Configure(TerminalFeatures.Defense | TerminalFeatures.ShipScan | TerminalFeatures.Survey));
                        Ok(gun.Room.SetPower(true));
                        var operatorDrone = World.FindDrone(1).Native;
                        operatorDrone.MoveToPosition(terminal.Native.transform.position);
                        operatorDrone.CurrentRoom = terminal.Room.Native;
                        var pry = World.FindDrone(2).Native;
                        pry.MoveToPosition(inner.Rooms[0].Center);
                        pry.CurrentRoom = inner.Rooms[0].Native;
                    }
                    abilities.AddRange(new[] { "int 1 " + terminal.Room.Label, "survey", "shipscan " + isolated.Label, "defense off",
                        "tow 3 " + hardware.TowId, "tow 3 off", "pry 2 " + inner.Label, "dock " + outer.Label, "def" });
                }
                else if (scenario == "solder") abilities.Add("solder " + inner.Label + " confirm");
                else if (scenario == "decontaminate")
                {
                    if (Host) Ok(isolated.Radiate("radiation", 0.5f));
                    abilities.Add("decontaminate " + isolated.Label);
                }
                else if (scenario == "overload")
                {
                    if (Host)
                    {
                        // Even the minimum overload roll must destroy the inlet.
                        entry.Inlet.Native.TakeDamage(25, DamageType.Physical, null);
                        Ok(entry.Inlet.SetPower(true));
                    }
                    abilities.Add("overload " + entry.Label + " confirm");
                }
                else
                {
                    var destinations = ShipSystems.Destinations;
                    Check(destinations.Length > 1, "Missing transport receiver");
                    isolated = destinations[1];
                    abilities.Add("transport");
                    abilities.Add("transport 1 2 " + isolated.Label);
                    abilities.Add("transport all home");
                    step = 13;
                    return;
                }
                Next();
                break;
            case 13:
                if (!Together("destination", isolated.Label)) return;
                if (Host)
                {
                    var receiver = isolated.ItemsOfType<TransporterReceiver>()[0];
                    var signal = SystemsFrame.Signal(receiver);
                    signal.CurrentStrength = TransporterShipUpgrade.ReceiverStrengthEnum.None;
                    signal.delayUntilEventChange = 42;
                    receiver.IsResponding = false;
                    isolated.Native.UpdateTransporterReceiver(signal.CurrentStrength);
                }
                step = 11;
                break;
            case 11:
            case 12:
                var testReceiver = isolated.ItemsOfType<TransporterReceiver>()[0];
                var testSignal = SystemsFrame.Signal(testReceiver);
                bool weak = step == 12;
                var outline = (TransporterShipUpgrade.ReceiverStrengthEnum)AccessTools.Field(typeof(Room),
                    "currentTransporterState").GetValue(isolated.Native);
                if (!AllObserved("signal-" + step, !testReceiver.IsOffline && testReceiver.IsResponding == weak &&
                    outline == testSignal.CurrentStrength &&
                    testSignal.CurrentStrength == (weak ? TransporterShipUpgrade.ReceiverStrengthEnum.Weak :
                        TransporterShipUpgrade.ReceiverStrengthEnum.None) &&
                    testSignal.delayUntilEventChange >= 30 && testSignal.delayUntilEventChange <= 42 &&
                    Array.Exists(ShipSystems.Destinations, r => r.Native == isolated.Native) == weak)) return;
                if (Host)
                {
                    testReceiver.IsResponding = true;
                    testSignal.CurrentStrength = weak ? TransporterShipUpgrade.ReceiverStrengthEnum.Strong :
                        TransporterShipUpgrade.ReceiverStrengthEnum.Weak;
                    isolated.Native.UpdateTransporterReceiver(testSignal.CurrentStrength);
                }
                step = weak ? 9 : 12;
                break;
            case 9:
                int expected = scenario == "abilities" && index == 1 ? (int)Order.Flag : 0;
                if (!Seen("private", index))
                {
                    if (denied < expected || scenario == "decontaminate" && !isolated.IsContaminated) return;
                    if (scenario == "overload")
                    {
                        if (!entry.IsPowered || entry.Inlet.Native.CurrentHitPoints > 75) return;
                        overloadCharges = ((IStorageUpgrade)ShipSystems.Get(ShipUpgradeType.PermOverload)).Quantity;
                    }
                    Check(denied == expected && results.Count == 0, "Invalid orders escaped validation");
                }
                if (!Together("private")) return;
                if (scenario == "abilities" || scenario == "transport")
                {
                    if (index == 1 && Views.Mode != CameraMode.Drone) Focus(3);
                    int operatorSeat = Session.Pilots.Owner(3);
                    if (operatorSeat < 0 || Session.Players[operatorSeat] != "Player 1") return;
                    if (Views.Mode != CameraMode.Drone) Focus(3);
                    if (!Together("listening")) return;
                }
                if (MissionControl.IsPaused || !Session.AllReady || Session.Synchronizing ||
                    index == 1 && !Terminal.Available) return;
                if (index == 1) Issue(abilities[0]);
                Next();
                break;
            case 10:
                if (scenario == "abilities") heardTeleport |= World.FindDrone(2).Native.teleportSound.isPlaying;
                if (scenario == "transport") heardTransport |= World.FindDrone(1).Native.transportSound.isPlaying;
                if (scenario == "security") heardPry |= World.FindDrone(2).Native.prySound.isPlaying;
                int baseline = scenario == "abilities" && index == 1 ? (int)Order.Flag : 0;
                Check(denied == baseline, "Rejected valid order " + abilities[tested]);
                int reply = scenario == "security" ? tested + 1 : tested; // int expands to navigate and interface.
                if (results.Count <= reply || !Together("order-" + tested, results[reply])) return;
                if (scenario == "abilities" && abilities[tested].StartsWith("reroute ") &&
                    !abilities[tested].EndsWith("status"))
                {
                    bool connected = entry.Inlet.Native.rooms.Contains(gridRoom.Native);
                    if (!AllObserved("route-" + tested, connected == abilities[tested].Contains("+"))) return;
                }
                if (scenario == "legacy")
                {
                    var mechanic = World.FindDrone(1);
                    var kit = (RepairUpgrade)mechanic.Upgrade(DroneUpgradeType.Repair);
                    var turret = (SwarmTurretUpgrade)World.FindDrone(2).Upgrade(DroneUpgradeType.SwarmTurret);
                    if (tested == 0) Check(results[0].Contains(repairTarget), "Missing repair target");
                    if (tested == 1 && !AllObserved("fixed", kit.Quantity == 1 &&
                        mechanic.Upgrade(DroneUpgradeType.Scanner).BrokenState == BrokenStateEnum.OK &&
                        mechanic.Upgrade(DroneUpgradeType.Generator).BrokenState == BrokenStateEnum.ErrorsDetected)) return;
                    if (tested == 4 && !AllObserved("repaired-all", kit.Quantity == 0 &&
                        mechanic.Upgrade(DroneUpgradeType.Generator).BrokenState == BrokenStateEnum.OK)) return;
                    if (tested >= 2 && !AllObserved("armed-" + tested, turret.isArmed() == (tested == 2))) return;
                }
                if (scenario == "abilities")
                {
                    string action = abilities[tested];
                    if (tested < 8)
                    {
                        var one = World.FindDrone(1).Native;
                        var source = tested < 2 ? one.motionSensorSound : tested < 4 ? one.shieldSound :
                            tested < 6 ? one.stealthSound : World.FindDrone(2).Native.sonicSound;
                        if (!AllObserved("loop-" + tested, source.isPlaying == action.EndsWith(" on"))) return;
                        if (tested == 2 && !ShieldCycle(one)) return;
                        if (tested == 4 || tested == 5)
                        {
                            bool hidden = tested == 4;
                            if (!AllObserved("stealth-" + tested, one.IsHidden == hidden &&
                                ModelMatches(one, "_imagePlaneRenderer", hidden) &&
                                ModelMatches(one, "_imagePlaneSVRenderer", hidden))) return;
                        }
                    }
                    if (Host && action == "pickup 3 all") Check(Deployables.All.Length == 0, "Failed to retrieve trap");
                    if (action.StartsWith("teleport"))
                    {
                        var device = World.FindDrone(2).Upgrade(DroneUpgradeType.Teleporter);
                        float left = (float)AccessTools.Field(typeof(TeleporterUpgrade), "timeTilNextJump").GetValue(device);
                        if (!AllObserved("teleport-cooldown", heardTeleport && left > 0 && left <= 2 &&
                            !(bool)AccessTools.Field(typeof(TeleporterUpgrade), "canJump").GetValue(device))) return;
                    }
                    if (action.StartsWith("destruct"))
                    {
                        bool armed = (bool)AccessTools.Field(typeof(Drone), "isInSelfDestructMode").GetValue(World.FindDrone(3).Native);
                        bool expectedArmed = tested == abilities.Count - 2;
                        float fuse = DroneFrame.DestructTime(World.FindDrone(3).Native);
                        bool warning = Array.Exists(HazardFrame.Active, h => h.Kind == Danger.SelfDestruct &&
                            h.Location == "Drone 3" && Math.Abs(h.Remaining(MissionControl.Seconds) - fuse) < 0.5f);
                        if (!AllObserved("fuse-" + tested, armed == expectedArmed && warning == expectedArmed &&
                            (expectedArmed ? fuse > 50 && fuse <= 60 : fuse == 0))) return;
                    }
                }
                if (scenario == "security")
                {
                    if (tested == 0 && !AllObserved("connected", terminal.Connected && heardInterface)) return;
                    if (tested == 4 && !AllObserved("towed",
                        World.FindDrone(3).TowTarget is ShipUpgradeInGameObject module &&
                        module.ThisUpgrade.UpgradeType == ShipUpgradeType.RemotePower)) return;
                    if (tested == 5 && index == 1) Focus(2);
                    if (tested == 6 && !AllObserved("pried", inner.State == DoorState.Open && (index != 1 || heardPry))) return;
                    if (tested == 7)
                    {
                        if (!AllObserved("docked", outer.IsDocked && heardDock && !BoardingShip.Instance.IsRedockingShip)) return;
                        if (!Together("airlock-power", outer.IsPowered + "/" + outer.Corridor.isPowered)) return;
                    }
                    if (tested == 8 && !AllObserved("armed", gun.Armed)) return;
                }
                if (scenario == "decontaminate" && !AllObserved("clean", !isolated.IsContaminated)) return;
                if (scenario == "overload" && !AllObserved("overloaded", entry.Inlet.Native.IsDead &&
                    !entry.Inlet.IsPowered && !entry.IsPowered &&
                    ((IStorageUpgrade)ShipSystems.Get(ShipUpgradeType.PermOverload)).Quantity == overloadCharges - 1)) return;
                if (scenario == "overload" && !Together("destroyed-inlet",
                    entry.Inlet.Native.GetComponent<UnityEngine.Renderer>().sharedMaterial.color.ToString())) return;
                if (scenario == "transport" && tested > 0 && !AllObserved("jumped-" + tested,
                    World.FindDrone(1).Room?.IsBoardingVessel == (tested == 2) &&
                    World.FindDrone(2).Room?.IsBoardingVessel == (tested == 2) && heardTransport && ShipSystems.TransportReady)) return;
                // A slow peer can start a bounded recovery pause between the
                // action and its acknowledgement. Wait for the terminal.
                if (MissionControl.IsPaused || !Session.AllReady || Session.Synchronizing ||
                    index == 1 && !Terminal.Available) return;
                if (++tested < abilities.Count)
                {
                    if (index == 1) Issue(abilities[tested]);
                    return;
                }
                if (scenario == "solder") Check(inner.IsWelded, "No weld");
                if (scenario == "decontaminate") Check(!isolated.IsContaminated, "No cleanup");
                Log("Accepted " + tested + " shared orders and saw " + denied + " private rejections");
                if (scenario == "abilities")
                {
                    if (index == 1) Issue("destruct 2 confirm");
                    step = 14;
                    return;
                }
                if (scenario == "security")
                {
                    step = 17;
                    return;
                }
                if (scenario == "transport")
                {
                    if (Host)
                    {
                        var device = ShipSystems.Get(ShipUpgradeType.Transporter);
                        var type = typeof(TransporterShipUpgrade);
                        AccessTools.Field(type, "allowedReceiverUses").SetValue(device, 0);
                        AccessTools.Method(type, "ReceiverWentOffline").Invoke(device, null);
                        AccessTools.Field(type, "failSafe").SetValue(device, true);
                        AccessTools.Field(type, "timerLastAttempt").SetValue(device, 2f);
                        AccessTools.Field(type, "strengthErraticFactor").SetValue(device, 0.625f);
                    }
                    step = 21;
                    return;
                }
                Finish("PASS");
                break;
            case 14:
                var armedDrone = World.FindDrone(2).Native;
                if (DroneFrame.DestructTime(armedDrone) <= 0) return;
                if (Host && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                if (!MissionControl.IsPaused) return;
                pausedFuse = DroneFrame.DestructTime(armedDrone);
                var countdown = AccessTools.Field(typeof(Drone), "timerIntPrev").GetValue(armedDrone);
                if (!Together("paused-fuse", pausedFuse.ToString("R") + "/" + countdown)) return;
                if (index == 1)
                {
                    Disconnect(Session);
                    AccessTools.Field(typeof(Drone), "isInSelfDestructMode").SetValue(armedDrone, false);
                    AccessTools.Field(typeof(Drone), "_selfDestructTimer").SetValue(armedDrone, 0f);
                }
                Next();
                break;
            case 15:
                if (!Session.AllReady || (Host || index == 1) && Session.Reconnects == 0) return;
                if (!AllObserved("restored-fuse", MissionControl.IsPaused &&
                    DroneFrame.DestructTime(World.FindDrone(2).Native) == pausedFuse)) return;
                if (Host) Ok(MissionControl.Resume());
                Next();
                break;
            case 16:
                var lost = World.FindDrone(2).Native;
                heardDestruct |= lost.explosionSound.isPlaying;
                if (!lost.IsDead || DroneFrame.DestructTime(lost) != 0 ||
                    Array.Exists(HazardFrame.Active, h => h.Kind == Danger.SelfDestruct)) return;
                Check(explosions == (Host ? 1 : 0), "Duplicate or missing detonation");
                if (!AllObserved("blast-sound", heardDestruct)) return;
                if (!Together("blast-result", lost.CurrentHitPoints + "/" + lost.CanBeFullyRepaired + "/" +
                    World.FindDrone(1).Health + "/" + World.FindDrone(3).Health)) return;
                Log("Host-only detonation and matching casualty");
                Finish("PASS");
                break;
            case 17:
                var manager = TerminalManager.Instance;
                Check(manager.TerminalAccessed, "Missing terminal command discovery");
                var commands = manager.QueryAvailableCommands().ConvertAll(c => c.CommandNameLower);
                Check(commands.Count > 0, "Missing terminal command suggestions");
                if (!Host && Views.Mode != CameraMode.Drone) Focus(2);
                if (!Together("before-volley", string.Join("/", commands.ToArray()))) return;
                if (Host) Ok(Enemies.Spawn(EnemyKind.PatrolBot, gun.Room, out patrol));
                Next();
                break;
            case 18:
                if (!AllObserved("volley", Host || ((DungeonDefense)gun.Native).defenseFireSound.isPlaying)) return;
                var wreck = Array.Find(Enemies.All, e => e.Kind == EnemyKind.PatrolBot && e.IsDead);
                if (wreck == null) return;
                Check((bool)AccessTools.Field(typeof(PatrolBotEnemy), "_updatedVisualsForDeath").GetValue(wreck.Native),
                    "Missing patrol bot death visual");
                if (!Together("wreck", wreck.Native.GetComponent<UnityEngine.Renderer>().sharedMaterial.color.ToString("F2"))) return;
                Log("Defense fired from schematic view and played the volley in drone view");
                Focus(0);
                Next();
                break;
            case 19:
                if (Views.Mode != CameraMode.Schematic || UnityEngine.Time.realtimeSinceStartup - started < 1.5f) return;
                var icon = (UnityEngine.Renderer)AccessTools.Field(typeof(RoomItem), "svOverlayObjectRenderer")
                    .GetValue(terminal.Native);
                Check(terminal.Connected && icon.material.color == terminal.Native.ActiveColor,
                    "Discovery blink reset a connected terminal");
                if (!Together("connected-icon")) return;
                Focus(1);
                Next();
                break;
            case 20:
                if (Views.Mode != CameraMode.Drone || UnityEngine.Time.realtimeSinceStartup - started < 1.5f) return;
                foreach (var defense in Devices.Defenses)
                    Check(!defense.Native.GetComponent<UnityEngine.Renderer>().enabled || defense.Room.IsVisible,
                        "Defense still visible outside the local camera");
                if (!Together("drone-view-defenses")) return;
                Finish("PASS");
                break;
            case 21:
                var transporter = (TransporterShipUpgrade)ShipSystems.Get(ShipUpgradeType.Transporter);
                if (transporter.CanTransport || !Together("exhausted")) return;
                Check((bool)AccessTools.Field(typeof(TransporterShipUpgrade), "failSafe").GetValue(transporter) &&
                    (float)AccessTools.Field(typeof(TransporterShipUpgrade), "strengthErraticFactor").GetValue(transporter) == 0.625f,
                    "Transporter lost retry or receiver timing");
                Log("Last signal exhausted and retry preserved");
                Finish("PASS");
                break;
        }
    }

    float shieldSince, minShieldAlpha = 1, maxShieldAlpha;
    bool sawDepletion, sawShieldHit, sawRecharge;

    bool ShieldCycle(Drone drone)
    {
        var shield = (ShieldUpgrade)World.FindDrone(1).Upgrade(DroneUpgradeType.Shield);
        var color = drone.ShieldUIObject.GetComponent<UnityEngine.Renderer>().material.color;
        if (!Seen("shield-hit"))
        {
            if (shieldSince == 0) shieldSince = UnityEngine.Time.realtimeSinceStartup;
            minShieldAlpha = Math.Min(minShieldAlpha, color.a);
            maxShieldAlpha = Math.Max(maxShieldAlpha, color.a);
            if (UnityEngine.Time.realtimeSinceStartup - shieldSince < 1.2f || !Together("shield-active")) return false;
            if (Host)
            {
                Ok(MissionControl.SetSpeed(0.5f));
                shield.TakeDamage(shield.TotalHitpoints, DamageType.Physical, null);
                Mark("shield-hit");
            }
            return false;
        }
        if (shield.CurrentHitPoints == 0)
        {
            Check(shield.IsDead, "Depleted shield still live");
            sawDepletion = true;
            sawShieldHit |= color.r > color.g + 0.1f;
        }
        else if (sawDepletion && !shield.IsDead) sawRecharge |= color.g > color.r + 0.1f;
        if (!sawDepletion || shield.CurrentHitPoints < 3) return false;
        Check(sawShieldHit && sawRecharge && maxShieldAlpha - minShieldAlpha > 0.05f,
            "Shield hit, recharge or active pulse missing " + sawShieldHit + "/" + sawRecharge +
            "/" + minShieldAlpha + "/" + maxShieldAlpha);
        if (!Together("shield-recharged")) return false;
        if (Host) Ok(MissionControl.SetSpeed(1));
        Log("Shield pulse, depletion, hit and recharge matched");
        return true;
    }

    static bool ModelMatches(Drone drone, string field, bool hidden)
    {
        var model = (UnityEngine.Renderer)AccessTools.Field(typeof(Drone), field).GetValue(drone);
        return model != null && Math.Abs(model.material.color.a - (hidden ? 0.5f : 1f)) < 0.02f;
    }
}
