using System;
using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // All game references are resolved again on the host at execution time.
    // Never pass received text, object names or reflection targets to the parser.
    internal static class OrderExecution
    {
        static string response;
        static bool executing;
        static readonly ActionResult invalid = ActionResult.Reject("Invalid order or target.");

        public static DroneUpgradeType Upgrade(Order order)
        {
            switch (order)
            {
                case Order.Generator: return DroneUpgradeType.Generator;
                case Order.Scan: return DroneUpgradeType.Scanner;
                case Order.Motion: return DroneUpgradeType.AreaSensor;
                case Order.Shield: return DroneUpgradeType.Shield;
                case Order.Stealth: return DroneUpgradeType.StealthField;
                case Order.Sonic: return DroneUpgradeType.Sonic;
                case Order.Interface: return DroneUpgradeType.Interface;
                case Order.Turret: return DroneUpgradeType.BruteTurret;
                case Order.Teleport: return DroneUpgradeType.Teleporter;
                case Order.Pry: return DroneUpgradeType.Pry;
                case Order.Repair: return DroneUpgradeType.Repair;
                case Order.Sensor: return DroneUpgradeType.Sensor;
                case Order.Lure: return DroneUpgradeType.Lure;
                case Order.Trap: return DroneUpgradeType.Trap;
                case Order.Stun: return DroneUpgradeType.Stun;
                case Order.Mine: return DroneUpgradeType.ProximityMine;
                case Order.Probe: return DroneUpgradeType.Probe;
                case Order.Gather: return DroneUpgradeType.Gatherer;
                case Order.TowEquipment:
                case Order.Tow: return DroneUpgradeType.Tow;
                default: return DroneUpgradeType.Undefined;
            }
        }

        [HarmonyPatch(typeof(ConsoleWindow3), "SendConsoleResponse")]
        internal static class Reply
        {
            static void Prefix(string __0)
            {
                if (executing && !string.IsNullOrEmpty(__0)) response = __0;
            }
        }

        public static void Apply(Session game, int slot, PilotInput input)
        {
            if (!game.Hosting) return;
            response = null;
            ActionResult result;
            executing = true;
            try { result = Execute(input); }
            finally { executing = false; }

            string action = input.Command == Order.NavigateDoor ? "navigate" : input.Command == Order.TowEquipment
                ? "tow" : input.Command.ToString().ToLowerInvariant();
            string subject = input.OrderDrone == 0 ? action : action + " " + input.OrderDrone;
            if (input.Option != Option.Default) subject += " " + input.Option.ToString().ToLowerInvariant();
            string message = result.Succeeded ? response ?? "OK" : result.Reason;
            var line = game.Players[slot] + " > " + subject + "  " + message;
            var reply = new WorldEvent(EventKind.CommandResult, slot: slot, position: result.Succeeded ? 0 : 1,
                message: Protocol.Line(line));
            if (result.Succeeded) game.Broadcast(reply);
            else game.Notify(slot, reply);
        }

        static bool Toggle(Option option) => option == Option.Default || option == Option.On || option == Option.Off;
        static bool Enable(Option option, bool active) => option == Option.On || option == Option.Default && !active;

        static RoomHandle Room(int index)
        {
            var list = World.Rooms;
            if (index < 0 || index >= list.Length) return null;
            var room = list[index];
            return room.IsBoardingVessel || room.IsOnSchematic || room.IsDiscovered ? room : null;
        }

        static bool Known(DoorHandle door) => door.IsDocked || door.Corridor.onSchematic ||
            Array.Exists(door.Rooms, room => room.IsDiscovered || room.IsBoardingVessel);

        static DoorHandle Door(int index)
        {
            var list = World.Doors;
            return index >= 0 && index < list.Length && Known(list[index]) ? list[index] : null;
        }

        static ActionResult DoorOrder(PilotInput input)
        {
            bool open = input.Command == Order.Open;
            if (input.Option == Option.All && input.Command != Order.Dock)
            {
                int changed = 0;
                foreach (var door in World.Doors)
                {
                    if (!Known(door) || door.IsAirlock || open && door.ExposesVacuum ||
                        (door.State == DoorState.Open) == open) continue;
                    if ((open ? door.Open() : door.Close()).Succeeded) changed++;
                }
                response = changed + " doors changed";
                return ActionResult.Success;
            }
            var selected = Door(input.Target);
            if (selected == null || input.Option != Option.Default && !(open && input.Option == Option.Confirm)) return invalid;
            response = selected.Label;
            if (input.Command == Order.Dock) return selected.Dock();
            if (open) return selected.Open(input.Option == Option.Confirm);
            return selected.Close();
        }

        static ActionResult Security(PilotInput input)
        {
            TerminalFeatures need = input.Command == Order.Survey ? TerminalFeatures.Survey :
                input.Command == Order.Defense ? TerminalFeatures.Defense : TerminalFeatures.ShipScan;
            var link = Array.Find(Devices.Terminals, t => t.Connected && t.Powered && !t.Destroyed &&
                (t.Features & need) != 0 && !((DungeonTerminal)t.Native).IsStunned);
            if (link == null) return ActionResult.Reject("Connect to an interface with that capability.");
            if (input.Command == Order.Survey)
                return input.Option == Option.Default ? link.Survey() : invalid;
            if (input.Command == Order.ShipScan)
            {
                var room = input.Option == Option.Default ? Room(input.Target) : null;
                if (room == null && input.Option != Option.All) return invalid;
                var result = link.Scan(out var readings, room);
                response = Array.FindAll(readings, reading => reading.Scanned).Length + " rooms scanned";
                return result;
            }
            if (!Toggle(input.Option)) return invalid;
            int count = 0;
            foreach (var defense in Devices.Defenses)
                if (defense.Powered && !defense.Destroyed &&
                    link.ControlDefense(defense, Enable(input.Option, defense.Armed)).Succeeded) count++;
            response = count + " defenses responding";
            return count == 0 ? ActionResult.Reject("No powered defense.") : ActionResult.Success;
        }

        static ActionResult Execute(PilotInput input)
        {
            if (!World.IsLoaded || GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon?.InternalId != input.Ship ||
                MissionControl.IsPaused || !GlobalSettings.MissionStarted || Mission.Current.IsExiting)
                return ActionResult.Reject("The mission is not accepting orders.");
            if (input.Command != Order.Loot && input.Command != Order.Swap && (input.SourceSlot != 0 || input.TargetSlot != 0))
                return invalid;
            if (!input.NeedsDrone)
            {
                if (input.OrderDrone != 0 || input.Command == Order.None) return invalid;
                if (input.Command == Order.Open || input.Command == Order.Close || input.Command == Order.Dock)
                    return DoorOrder(input);
                return Security(input);
            }
            var drone = World.FindDrone(input.OrderDrone);
            if (drone == null || drone.IsSalvage || drone.Native.IsDead || drone.Native.IsDisabledButAlive ||
                drone.Native.IsInSpace || drone.Native.IsStunned || drone.Native.InterfaceDisconnected ||
                drone.Native.IsBeingSwapped || drone.Native.IsUnderShipControl || drone.Native.IsBeingTowed ||
                drone.Native.isBeingPulledOut) return ActionResult.Reject("Drone unavailable.");
            var action = input.Option;
            if (input.Command == Order.Stop)
                return action == Option.Default ? drone.CancelMovement() : invalid;
            if (drone.Native.isPumpingFuel) return ActionResult.Reject("Drone gathering fuel.");
            if (input.Command == Order.Navigate || input.Command == Order.NavigateDoor)
            {
                if (action != Option.Default) return invalid;
                RoomHandle target;
                if (input.Command == Order.NavigateDoor)
                {
                    var door = Door(input.Target);
                    if (door == null || drone.Room == null ||
                        !Array.Exists(door.Rooms, r => r.Native == drone.Room.Native)) return invalid;
                    target = Array.Find(door.Rooms, r => r.Native != drone.Room.Native);
                }
                else target = Room(input.Target);
                if (target == null) return invalid;
                response = "to " + target.Label;
                return drone.Navigate(target);
            }
            if (input.Command == Order.Swap || input.Command == Order.Loot) return Transfer(input, drone.Native);
            var type = Upgrade(input.Command);
            var item = drone.Upgrade(type);
            if (item == null || item.IsBroken || !item.PoweredUp)
                return ActionResult.Reject("Working " + type + " upgrade required.");
            bool enable = Enable(action, item.IsActivated);
            switch (input.Command)
            {
                case Order.Gather:
                    if (action == Option.List)
                    {
                        response = drone.Scrap + " scrap, " + drone.PropulsionFuel + " fuel, " + drone.JumpFuel + " jump";
                        return ActionResult.Success;
                    }
                    if (drone.Room == null || drone.Native.isGatheringLoot || action != Option.Default && action != Option.All)
                        return invalid;
                    return Native(item, action == Option.All ? "all" : null);
                case Order.Tow:
                case Order.TowEquipment:
                    return Tow(input, drone, item);
                case Order.Generator:
                    if (!Toggle(action)) return invalid;
                    if (item.IsActivated == enable) return ActionResult.Success;
                    if (!enable) return drone.Generator(false);
                    if (drone.Room?.Inlet == null || drone.Room.Inlet.IsPowered ||
                        drone.Room.Inlet.Native.IsDead || drone.Room.Inlet.Native.IsStunned)
                        return ActionResult.Reject("No available inlet in this room.");
                    // The native toggle binds the inlet when the drone arrives.
                    // The explicit 'on' branch omits that binding in 1.205.
                    return Native(item, null);
                case Order.Scan: return action == Option.Default ? drone.ScanSalvage() : invalid;
                case Order.Motion: return Toggle(action) ? drone.Motion(enable) : invalid;
                case Order.Shield: return Toggle(action) ? drone.Shield(enable) : invalid;
                case Order.Stealth: return Toggle(action) ? drone.Stealth(enable) : invalid;
                case Order.Sonic: return Toggle(action) ? drone.Sonic(enable) : invalid;
                case Order.Interface: return Toggle(action) || action == Option.List ? Native(item,
                    action == Option.Default ? null : action.ToString().ToLowerInvariant()) : invalid;
                case Order.Turret:
                    if (action == Option.Safety) return drone.SetTurret(true, true);
                    return Toggle(action) ? drone.SetTurret(Enable(action, drone.TurretArmed || drone.TurretSafety)) : invalid;
                case Order.Teleport:
                    var target = Room(input.Target);
                    return action == Option.Default && target != null ? drone.Teleport(target) : invalid;
                case Order.Pry:
                    var door = Door(input.Target);
                    if (door == null || action != Option.Default || door.ExposesVacuum || drone.Room == null ||
                        !Array.Exists(door.Rooms, r => r.Native == drone.Room.Native)) return invalid;
                    return Native(item, door.Native.LabelSimple);
                case Order.Repair:
                    var choices = drone.RepairTargets;
                    if (action != Option.Default || choices.Length != 1) return ActionResult.Reject("Select a single repair target.");
                    return drone.FieldRepair(choices[0]);
                default:
                    if (!(item is IDropperUpgrade) || drone.Room == null) return invalid;
                    if (action == Option.Pickup) return drone.Retrieve(type, out _);
                    if (action == Option.Detonate && item is TrapUpgrade trap)
                        return trap.Detonate(true) ? ActionResult.Success : ActionResult.Reject("No trap ready.");
                    if (action != Option.Default || item.CooldownTimer > 0) return invalid;
                    return drone.Deploy(type, out _);
            }
        }

        static ActionResult Native(BaseDroneUpgrade item, string parameter)
        {
            string name = item.CommandValue;
            var arguments = new List<string>();
            if (!string.IsNullOrEmpty(parameter)) arguments.Add(parameter);
            // The command has already been dispatched to a single drone. A second
            // drone selector makes ExecuteCommandAfterState ignore it on arrival.
            var command = new ExecutedCommand(new CommandDefinition(name, ""), arguments,
                new List<int>(), name + (arguments.Count > 0 ? " " + parameter : ""));
            item.ExecuteCommand(command, false);
            if (command.RequestConfirmation) return ActionResult.Reject("Ask the host to confirm this operation.");
            return command.Handled ? ActionResult.Success : invalid;
        }

        static ActionResult Tow(PilotInput input, DroneHandle drone, BaseDroneUpgrade item)
        {
            if (input.Option == Option.Off || input.Option == Option.Default && input.Target == 0 &&
                input.Command == Order.Tow && drone.TowTarget != null) return drone.ReleaseTow();
            if (input.Option != Option.Default && input.Option != Option.On) return invalid;
            if (drone.TowTarget != null || drone.Room == null) return ActionResult.Reject("Release the current tow first.");
            if (input.Command == Order.TowEquipment)
            {
                var hardware = DungeonManager.Instance.ShipUpgrades.Find(u => u != null && u.ThisUpgrade?.Id == input.Target);
                return hardware != null && hardware.roomLocation == drone.Room.Native && hardware.CanBeTowed &&
                    !hardware.IsBeingTowed ? Native(item, hardware.TowId) : invalid;
            }
            if (input.Target == 0) return Native(item, null);
            var tow = OrderSyntax.Find(input.Target);
            return tow != null && tow.CurrentRoom == drone.Room.Native && tow.IsDead && tow.CanBeTowed &&
                !tow.IsBeingTowed ? Native(item, tow.TowId) : invalid;
        }

        static bool HasSlot(Drone d, int slot) => slot >= 0 && slot < d.NumberOfUpgradeSlots && slot < d.Upgrades.Count;

        static ActionResult Transfer(PilotInput input, Drone active)
        {
            var other = OrderSyntax.Find(input.Target);
            if (other == null || active == other || active.CurrentRoom == null || other.CurrentRoom != active.CurrentRoom ||
                other.IsInSpace || other.IsBeingTowed || active.isMoving || other.isMoving || other.IsBeingSwapped || other.isPumpingFuel ||
                active.isGatheringLoot || other.isGatheringLoot || active.ItemBeingTowed != null || other.ItemBeingTowed != null)
                return ActionResult.Reject("Stop both drones in the same room.");
            int from = input.SourceSlot - 1, to = input.TargetSlot - 1;
            if (input.Command == Order.Loot)
            {
                if (!other.IsDead) return ActionResult.Reject("Use swap for a working drone.");
                if (input.Option == Option.List)
                {
                    var list = new List<string>();
                    foreach (var gear in other.Upgrades) if (gear != null) list.Add(gear.CommandValue);
                    response = list.Count == 0 ? "No upgrades." : string.Join(", ", list.ToArray());
                    return ActionResult.Success;
                }
                var swap = active;
                active = other;
                other = swap;
                to = other.Upgrades.FindIndex(u => u == null);
            }
            if (input.Option != Option.Default || !HasSlot(active, from) || !HasSlot(other, to))
                return ActionResult.Reject("Check both slots and available space.");
            var a = active.Upgrades[from];
            var b = other.Upgrades[to];
            if (a == null && b == null || input.Command == Order.Loot && (a == null || b != null) ||
                a?.IsActivated == true || b?.IsActivated == true)
                return ActionResult.Reject("Check the slots and turn off active upgrades first.");
            if (a != null) active.RemoveDroneUpgrade(from, false);
            if (b != null) other.RemoveDroneUpgrade(to, false);
            if ((a == null || other.AddDroneUpgrade(to, a)) && (b == null || active.AddDroneUpgrade(from, b)))
            {
                response = "equipment transferred";
                return ActionResult.Success;
            }
            if (other.Upgrades[to] != null) other.RemoveDroneUpgrade(to, false);
            if (active.Upgrades[from] != null) active.RemoveDroneUpgrade(from, false);
            if (a != null) active.AddDroneUpgrade(from, a);
            if (b != null) other.AddDroneUpgrade(to, b);
            return ActionResult.Reject("Equipment transfer refused.");
        }
    }
}
