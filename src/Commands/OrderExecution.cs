using System;
using System.Collections.Generic;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    // All game references are resolved again on the host at execution time.
    // Never pass received text, object names or reflection targets to the parser.
    internal static class OrderExecution
    {
        static string response;
        static readonly ActionResult invalid = ActionResult.Reject("Invalid order or target.");

        // Vanilla looks up visible scrap in roomItems, even in a corridor.
        // Only repair piles physically inside a connected, open doorway.
        static void PrepareDoorScrap(Drone drone)
        {
            var dungeon = DungeonManager.Instance;
            if (dungeon.LootItems == null) return;
            foreach (var passage in dungeon.corridors)
            {
                if (passage?.door == null || passage.door.state != DoorState.Open ||
                    passage.rooms.Length == 0 || drone.CurrentRoom != null && !passage.containsRoom(drone.CurrentRoom)) continue;
                var bounds = passage.GetComponent<Collider>().bounds;
                var room = drone.CurrentRoom;
                if (room == null)
                {
                    if (!bounds.Contains(drone.Position)) continue;
                    drone.CurrentCorridor = passage;
                    room = passage.rooms[0];
                }
                foreach (var pile in dungeon.LootItems)
                {
                    if (pile == null || pile.collected || !bounds.Contains(pile.transform.position) ||
                        !pile.CanGather() || !pile.HasBeenSeen()) continue;
                    if (pile.roomLocation != room)
                    {
                        pile.roomLocation?.roomItems.Remove(pile);
                        pile.roomLocation = room;
                    }
                    if (!room.roomItems.Contains(pile)) room.roomItems.Add(pile);
                }
            }
        }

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

        public static void Apply(Session game, int slot, PilotInput input)
        {
            if (!game.Hosting || QueuedOrder.Defer(game, slot, input)) return;
            response = null;
            ActionResult result;
            var replies = new List<WorldEvent>();
            MissionMessages.Order = replies;
            try { result = Execute(input); }
            finally { MissionMessages.Order = null; }

            string action = input.Command == Order.NavigateDoor ? "navigate" : input.Command == Order.TowEquipment
                ? "tow" : input.Command.ToString().ToLowerInvariant();
            string subject = input.OrderDrone == 0 ? action : action + " " + input.OrderDrone;
            if (input.Option != Option.Default) subject += " " + input.Option.ToString().ToLowerInvariant();
            string message = result.Succeeded ? response ?? "OK" : result.Reason;
            var line = game.Players[slot] + " > " + subject + "  " + message;
            var reply = new WorldEvent(EventKind.CommandResult, slot: slot, position: result.Succeeded ? 0 : 1,
                message: Protocol.Line(line));
            if (result.Succeeded)
            {
                game.Broadcast(reply);
                foreach (var output in replies) game.Broadcast(output);
            }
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
            var selected = input.Option == Option.All ? null : Door(input.Target);
            // Evaluate each toggle against the host's current state, even for
            // mixed open/closed lists and consecutive commands in one alias.
            if (input.Command == Order.Toggle)
            {
                if (selected == null || input.Option != Option.Default) return invalid;
                input.Command = selected.State == DoorState.Open ? Order.Close : Order.Open;
            }
            bool open = input.Command == Order.Open;
            // The native command parser exempts the airlock attached to our ship.
            // Shared orders call the door API directly, including room and label shortcuts.
            if (input.Command == Order.Close && HazardFrame.CloseDisabled && selected?.IsDocked != true)
                return ActionResult.Reject("'close' is a corrupted command.");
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

        static ActionResult SystemOrder(PilotInput input)
        {
            var option = input.Option;
            if (input.Command == Order.Solder)
            {
                var door = Door(input.Target);
                return option == Option.Confirm && door != null ? ShipSystems.Soder(door) : invalid;
            }
            if (input.Command == Order.Flag && input.Target == -1 && option == Option.Default)
            {
                foreach (var item in World.Rooms) if (item.Native.isFlagged) item.Native.ClearRoomFlag();
                GameAudio.Play2DSFX(GameAudio.SoundEnum.FlagRemoved);
                return ActionResult.Success;
            }
            if (input.Command == Order.Remote && option == Option.List)
            {
                if (!ShipSystems.Working(ShipUpgradeType.RemotePower)) return invalid;
                foreach (var item in World.Rooms)
                    if (item.IsOnSchematic && item.Inlet != null)
                        MissionMessages.Order.Add(new WorldEvent(EventKind.Console, message:
                            item.Label + (item.Inlet.IsPowered ? " powered" : " offline")) { Severity = 1 });
                return ActionResult.Success;
            }
            var room = Room(input.Target);
            if (room == null) return invalid;
            response = room.Label;
            switch (input.Command)
            {
                case Order.Flag:
                    if (option != Option.Default) return invalid;
                    GameAudio.Play2DSFX(room.Native.ToggleRoomFlag() ?
                        GameAudio.SoundEnum.FlagPlaced : GameAudio.SoundEnum.FlagRemoved);
                    return ActionResult.Success;
                case Order.Remote:
                    return Toggle(option) && room.Inlet != null ?
                        ShipSystems.RemotePower(room, Enable(option, room.Inlet.IsPowered)) : invalid;
                case Order.Cannon: return option == Option.Confirm ? ShipSystems.Cannon(room) : invalid;
                case Order.Overload: return option == Option.Confirm ? ShipSystems.Overload(room) : invalid;
                case Order.Decontaminate:
                    if (option != Option.Default || !room.IsContaminated ||
                        !ShipSystems.Working(ShipUpgradeType.PermDecontaminate)) return invalid;
                    var cleaner = ShipSystems.Get(ShipUpgradeType.PermDecontaminate);
                    var store = (IStorageUpgrade)cleaner;
                    int before = store.Quantity;
                    if (before <= 0) return ActionResult.Reject("No charges left.");
                    cleaner.ExecuteCommand(new ExecutedCommand(new CommandDefinition("decontaminate", ""),
                        new List<string> { room.Native.Label }, new List<int>(), "decontaminate " + room.Label), false);
                    return store.Quantity < before ? ActionResult.Success : invalid;
                case Order.Reroute:
                    if (!ShipSystems.Working(ShipUpgradeType.PowerManager) || room.Inlet == null ||
                        !room.Inlet.IsPowered || input.Route == null) return invalid;
                    var args = new List<string> { room.Native.Label };
                    if (option == Option.List && input.Route.Length == 0) args.Add("status");
                    else
                    {
                        if (input.Route.Length == 0 || option != Option.Default && option != Option.On) return invalid;
                        var seen = new List<int>();
                        foreach (int signed in input.Route)
                        {
                            int index = Math.Abs(signed) - 1;
                            var target = Room(index);
                            if (target == null || index == input.Target || seen.Contains(index) ||
                                signed < 0 && option == Option.Default || target.Inlet != null ||
                                !Array.Exists(target.PossibleSources, inlet => inlet.Native == room.Inlet.Native))
                                return invalid;
                            seen.Add(index);
                            args.Add((option == Option.Default ? "" : signed > 0 ? "+" : "-") + target.Native.Label);
                        }
                    }
                    var command = new ExecutedCommand(new CommandDefinition("reroute", ""), args, new List<int>(),
                        "reroute " + string.Join(" ", args.ToArray()));
                    ShipSystems.Get(ShipUpgradeType.PowerManager).ExecuteCommand(command, false);
                    return command.Handled ? ActionResult.Success : invalid;
                default: return invalid;
            }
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
                if (input.Command == Order.Transport) return TransportOrders.Execute(input);
                if (input.Command == Order.Open || input.Command == Order.Close || input.Command == Order.Toggle || input.Command == Order.Dock)
                    return DoorOrder(input);
                return input.Command >= Order.Remote ? SystemOrder(input) : Security(input);
            }
            var drone = World.FindDrone(input.OrderDrone);
            if (drone == null || drone.IsSalvage || drone.Native.IsDead || drone.Native.IsDisabledButAlive ||
                drone.Native.IsInSpace || drone.Native.IsStunned || drone.Native.InterfaceDisconnected ||
                drone.Native.IsBeingSwapped || drone.Native.IsUnderShipControl || drone.Native.IsBeingTowed ||
                drone.Native.isBeingPulledOut) return ActionResult.Reject("Drone unavailable.");
            var action = input.Option;
            // A rejected order during pumping must not cancel the scrap leg.
            if (drone.Native.isPumpingFuel && input.Command != Order.Stop)
                return ActionResult.Reject("Drone gathering fuel.");
            if (input.Command == Order.Stop)
            {
                if (action != Option.Default) return invalid;
                EquipmentState.CancelGathering(drone.Native);
                return drone.CancelMovement();
            }
            if (input.Command != Order.Gather && input.Command != Order.Pickup) drone.Native.isGatheringLoot = false;
            if (input.Command == Order.Navigate || input.Command == Order.NavigateDoor)
            {
                if (action != Option.Default) return invalid;
                RoomHandle target;
                string destination;
                if (input.Command == Order.NavigateDoor)
                {
                    var door = Door(input.Target);
                    if (door == null || drone.Room == null ||
                        !Array.Exists(door.Rooms, r => r.Native == drone.Room.Native)) return invalid;
                    target = Array.Find(door.Rooms, r => r.Native != drone.Room.Native);
                    destination = door.Label;
                }
                else
                {
                    target = Room(input.Target);
                    destination = target?.Label;
                }
                if (target == null) return invalid;
                if (target.Native == drone.Room?.Native)
                {
                    response = "already in " + target.Label;
                    return ActionResult.Success;
                }
                response = "to " + destination;
                var navigation = drone.Navigate(target);
                if (navigation.Succeeded)
                {
                    drone.Native.PlayCallSign();
                    Presentation.Cue(drone.Native, MissionEffect.CallSign);
                }
                return navigation;
            }
            if (input.Command == Order.Swap || input.Command == Order.Loot) return Transfer(input, drone.Native);
            if (input.Command == Order.Destruct || input.Command == Order.Pickup)
            {
                bool destruct = input.Command == Order.Destruct;
                bool cancel = destruct && action == Option.Off && DroneFrame.DestructTime(drone.Native) > 0;
                if (destruct ? !cancel && action != Option.Confirm || input.Target < 1 || input.Target > 60 :
                    action != Option.Default && action != Option.All) return invalid;
                var name = destruct ? "destruct" : "pickup";
                var args = new List<string>();
                if (destruct) args.Add("t" + input.Target);
                else
                {
                    // Pickup also dispatches to the gatherer when one is installed.
                    if (drone.Upgrade(DroneUpgradeType.Gatherer) != null)
                    {
                        PrepareDoorScrap(drone.Native);
                        if (drone.Room == null && drone.Native.CurrentCorridor != null) action = Option.Default;
                    }
                    if (action == Option.All) args.Add("all");
                }
                // Drone.ExecuteCommand ignores an already dispatched command
                // with a second selector unless it targets a different drone.
                var command = new ExecutedCommand(new CommandDefinition(name, "", "", ConsoleCommandTarget.Drone),
                    args, new List<int>(),
                    name + " " + string.Join(" ", args.ToArray())) { RequestConfirmed = destruct && !cancel };
                drone.Native.ExecuteCommand(command, false);
                if (!destruct && action == Option.All && command.Handled)
                    EquipmentState.KeepGathering(drone.Upgrade(DroneUpgradeType.Gatherer));
                return command.Handled ? ActionResult.Success : invalid;
            }
            var type = Upgrade(input.Command);
            var item = drone.Upgrade(type);
            if (input.Command == Order.Turret && item == null)
                item = drone.Upgrade(DroneUpgradeType.SwarmTurret);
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
                    if (drone.Native.isGatheringLoot || action != Option.Default && action != Option.All)
                        return invalid;
                    PrepareDoorScrap(drone.Native);
                    if (drone.Room == null)
                    {
                        if (drone.Native.CurrentCorridor == null) return invalid;
                        // Native "all" requires a room. Plain gather checks both sides
                        // of the corridor and collects every overlapping pile.
                        action = Option.Default;
                    }
                    var result = Native(item, action == Option.All ? "all" : null);
                    if (result.Succeeded && action == Option.All) EquipmentState.KeepGathering(item);
                    return result;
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
                    if (item is SwarmTurretUpgrade swarm)
                    {
                        if (action == Option.Safety) swarm.EngageSaftey(true);
                        else if (!Toggle(action)) return invalid;
                        else if (Enable(action, swarm.isArmed() || swarm.isSaftey())) swarm.Arm();
                        else swarm.Disarm();
                        return ActionResult.Success;
                    }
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
                    if (action == Option.All && item is RepairUpgrade kit)
                    {
                        if (choices.Length == 0 || !string.IsNullOrEmpty(input.RepairId)) return invalid;
                        if (choices.Length > kit.Quantity) return ActionResult.Reject("Not enough charges to repair all items.");
                        return Native(item, "all");
                    }
                    if (action == Option.List || action == Option.Default && choices.Length > 1 && string.IsNullOrEmpty(input.RepairId))
                    {
                        response = string.Join(", ", Array.ConvertAll(choices, choice => choice.RepairId));
                        return ActionResult.Success;
                    }
                    if (!string.IsNullOrEmpty(input.RepairId))
                        choices = Array.FindAll(choices, choice => string.Equals(choice.RepairId, input.RepairId,
                            StringComparison.OrdinalIgnoreCase));
                    if (action != Option.Default || choices.Length != 1)
                        return ActionResult.Reject("Use repair [drone] list, then specify one repair ID.");
                    return drone.FieldRepair(choices[0]);
                default:
                    if (!(item is IDropperUpgrade) || drone.Room == null) return invalid;
                    if (action == Option.Pickup) return drone.Retrieve(type, out _);
                    if (action == Option.Detonate && item is TrapUpgrade)
                    {
                        bool detonated = false;
                        foreach (var gear in drone.Native.Upgrades)
                            if (gear is TrapUpgrade trap) detonated |= trap.Detonate(false);
                        return detonated ? ActionResult.Success : ActionResult.Reject("No trap ready.");
                    }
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
                // Outside latch range the native approach search lowercases
                // the item's ID but compares it with the verbatim argument.
                return hardware != null && hardware.roomLocation == drone.Room.Native && hardware.CanBeTowed &&
                    !hardware.IsBeingTowed ? Native(item, hardware.TowId.ToLower()) : invalid;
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
