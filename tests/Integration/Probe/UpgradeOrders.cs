using System;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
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
                if (Host)
                {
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
                        PlaceHardware(World.FindDrone(3).Native);
                    }
                    if (scenario == "abilities")
                    {
                        Fit(1, DroneUpgradeType.AreaSensor, DroneUpgradeType.StealthField, DroneUpgradeType.Shield);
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
                    if (Host) Ok(entry.Inlet.SetPower(true));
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
                }
                step = 11;
                break;
            case 11:
            case 12:
                var testReceiver = isolated.ItemsOfType<TransporterReceiver>()[0];
                var testSignal = SystemsFrame.Signal(testReceiver);
                bool weak = step == 12;
                if (!AllObserved("signal-" + step, !testReceiver.IsOffline && testReceiver.IsResponding == weak &&
                    testSignal.CurrentStrength == (weak ? TransporterShipUpgrade.ReceiverStrengthEnum.Weak :
                        TransporterShipUpgrade.ReceiverStrengthEnum.None) &&
                    testSignal.delayUntilEventChange >= 30 && testSignal.delayUntilEventChange <= 42 &&
                    Array.Exists(ShipSystems.Destinations, r => r.Native == isolated.Native) == weak)) return;
                if (Host)
                {
                    testReceiver.IsResponding = true;
                    testSignal.CurrentStrength = weak ? TransporterShipUpgrade.ReceiverStrengthEnum.Strong :
                        TransporterShipUpgrade.ReceiverStrengthEnum.Weak;
                }
                step = weak ? 9 : 12;
                break;
            case 9:
                int expected = scenario == "abilities" && index == 1 ? (int)Order.Flag : 0;
                if (denied < expected || scenario == "decontaminate" && !isolated.IsContaminated ||
                    scenario == "overload" && !entry.IsPowered) return;
                Check(denied == expected && results.Count == 0, "Invalid orders escaped validation");
                if (!Together("private")) return;
                if (index == 1) Issue(abilities[0]);
                Next();
                break;
            case 10:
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
                    if (Host && action == "pickup 3 all") Check(Deployables.All.Length == 0, "Failed to retrieve trap");
                    if (action.StartsWith("teleport"))
                    {
                        var device = World.FindDrone(2).Upgrade(DroneUpgradeType.Teleporter);
                        float left = (float)AccessTools.Field(typeof(TeleporterUpgrade), "timeTilNextJump").GetValue(device);
                        if (!AllObserved("teleport-cooldown", left > 0 && left <= 2 &&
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
                    if (tested == 0 && !AllObserved("connected", terminal.Connected)) return;
                    if (tested == 4 && !AllObserved("towed", World.FindDrone(3).TowTarget != null)) return;
                    if (tested == 6 && !AllObserved("pried", inner.State == DoorState.Open)) return;
                    if (tested == 7 && !AllObserved("docked", outer.IsDocked)) return;
                    if (tested == 8 && !AllObserved("armed", gun.Armed)) return;
                }
                if (scenario == "decontaminate" && !AllObserved("clean", !isolated.IsContaminated)) return;
                if (scenario == "transport" && tested > 0 && !AllObserved("jumped-" + tested,
                    World.FindDrone(1).Room?.IsBoardingVessel == (tested == 2) &&
                    World.FindDrone(2).Room?.IsBoardingVessel == (tested == 2) && ShipSystems.TransportReady)) return;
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
                Finish("PASS");
                break;
            case 14:
                var armedDrone = World.FindDrone(2).Native;
                if (DroneFrame.DestructTime(armedDrone) <= 0) return;
                if (Host && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                if (!MissionControl.IsPaused) return;
                pausedFuse = DroneFrame.DestructTime(armedDrone);
                if (!Together("paused-fuse", pausedFuse.ToString("R"))) return;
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
                if (!lost.IsDead || DroneFrame.DestructTime(lost) != 0 ||
                    Array.Exists(HazardFrame.Active, h => h.Kind == Danger.SelfDestruct)) return;
                Check(explosions == (Host ? 1 : 0), "Duplicate or missing detonation");
                if (!Together("blast-result", lost.CurrentHitPoints + "/" + lost.CanBeFullyRepaired + "/" +
                    World.FindDrone(1).Health + "/" + World.FindDrone(3).Health)) return;
                Log("Host-only detonation and matching casualty");
                Finish("PASS");
                break;
        }
    }
}
