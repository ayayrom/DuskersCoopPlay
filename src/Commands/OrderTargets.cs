using System;
using System.Collections.Generic;
using DuskersAPI;

namespace CoopPlay
{
    // Resolve native names and destinations before expanding a command into
    // one order per pilot. Numeric targets are removed from the pilot list.
    internal static class OrderTargets
    {
        static bool HasUpgrade(DroneHandle drone, Order order)
        {
            var type = OrderExecution.Upgrade(order);
            return type == DroneUpgradeType.Undefined || drone.Upgrade(type) != null ||
                order == Order.Turret && drone.Upgrade(DroneUpgradeType.SwarmTurret) != null;
        }

        static int Operator(Order order)
        {
            if (Views.Mode == CameraMode.Drone) return NativePiloting.Selected?.Number ?? 0;
            int only = 0;
            foreach (var drone in World.Drones)
            {
                if (drone.Native.IsDead || !Fleet(drone.Number) || !HasUpgrade(drone, order)) continue;
                if (only != 0) return 0;
                only = drone.Number;
            }
            return only;
        }

        static bool Fleet(int number) => number >= 1 && number <= PilotTable.Drones;

        internal static string Parse(Order order, List<int> numbers, string target, Option option, List<PilotInput> requests)
        {
            var input = new PilotInput { Command = order, Option = option };
            string error = Resolve(ref input, numbers, target, out int destinationDrone);
            if (error != null) return error;
            if (input.NeedsDrone) return Drones(input, numbers, destinationDrone, requests);
            if (numbers.Count != 0) return "This command does not take a drone number.";
            requests.Add(input);
            return null;
        }

        static string Resolve(ref PilotInput input, List<int> numbers, string target, out int destinationDrone)
        {
            destinationDrone = 0;
            switch (input.Command)
            {
                case Order.Loot: return Loot(ref input, numbers, target);
                case Order.Tow: return Tow(ref input, numbers, target);
                case Order.Destruct: return Destruct(ref input, target);
                case Order.Repair:
                    if (target == null) return null;
                    if (target.Length > 32 || target.IndexOfAny(new[] { '|', '=', ':', '<', '>' }) >= 0)
                        return "Invalid repair ID.";
                    input.RepairId = target;
                    return null;
                case Order.Solder:
                    input.Target = target == null ? -1 : OrderSyntax.DoorIndex(World.FindDoor(target));
                    return input.Target < 0 ? "Specify a door or airlock." : null;
                case Order.Remote:
                case Order.Cannon:
                case Order.Overload:
                case Order.Decontaminate:
                    if (input.Command == Order.Remote && target == null && input.Option == Option.Default)
                    {
                        input.Option = Option.List;
                        return null;
                    }
                    input.Target = target == null ? -1 : OrderSyntax.RoomIndex(target);
                    return input.Target < 0 ? "Specify a known room." : null;
                case Order.Navigate:
                case Order.Teleport:
                case Order.Pry:
                case Order.ShipScan:
                    return Destination(ref input, numbers, target, out destinationDrone);
                default:
                    if (target == "drop" && input.Command >= Order.Sensor && input.Command <= Order.Probe &&
                        input.Option == Option.Default) return null;
                    return target == null ? null : "Unexpected target.";
            }
        }

        static string Destruct(ref PilotInput input, string target)
        {
            int seconds = 3;
            if (target != null && (!target.StartsWith("t", StringComparison.Ordinal) ||
                !int.TryParse(target.Substring(1), out seconds) || seconds < 1 || seconds > 60))
                return "Use destruct [drone] t1 through t60.";
            input.Target = seconds;
            return null;
        }

        static string Loot(ref PilotInput input, List<int> numbers, string target)
        {
            if (numbers.Count < 1 || numbers.Count > 2 || input.Option != Option.Default)
                return "Use loot [optional drone] [optional upgrade] [target drone].";
            input.Target = TakeLast(numbers);
            if (target == null)
            {
                input.Option = Option.List;
                return null;
            }
            var source = OrderSyntax.Find(input.Target);
            if (source == null) return "Unknown salvage drone.";
            int slot = SwapOrders.Slot(source, target);
            if (slot < 0 || slot >= 4) return "Upgrade unavailable or ambiguous on that drone.";
            input.SourceSlot = slot + 1;
            return null;
        }

        static string Tow(ref PilotInput input, List<int> numbers, string target)
        {
            if (numbers.Count > 2) return "Specify one tow target.";
            if (numbers.Count == 2 || numbers.Count == 1 &&
                (!Fleet(numbers[0]) || OrderSyntax.Find(numbers[0])?.IsDead == true))
                input.Target = TakeLast(numbers);
            if (target == null) return null;
            if (input.Target != 0) return "Specify one tow target.";
            int pilot = numbers.Count == 0 ? Operator(Order.Tow) : numbers[0];
            var room = Fleet(pilot) ? OrderSyntax.Find(pilot)?.CurrentRoom : null;
            if (room == null) return "Specify a drone in the target room.";

            // Match only known targets in the pilot's room. Never let the
            // ordering of replicas choose between two different IDs.
            ITowItem match = null;
            bool ambiguous = false;
            foreach (var candidate in TowCandidates(room))
            {
                string name = candidate is Drone unit ? unit.DroneName : candidate.TowId;
                if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase))
                {
                    match = candidate;
                    ambiguous = false;
                    break;
                }
                if (name?.StartsWith(target, StringComparison.OrdinalIgnoreCase) != true) continue;
                ambiguous = match != null;
                match = candidate;
            }
            if (ambiguous) return "Specify the full tow ID.";
            if (match is Drone wreck) input.Target = wreck.DroneNumber;
            else if (match is ShipUpgradeInGameObject equipment)
            {
                input.Command = Order.TowEquipment;
                input.Target = equipment.ThisUpgrade.Id;
            }
            else return "Unknown tow target.";
            return null;
        }

        static IEnumerable<ITowItem> TowCandidates(Room room)
        {
            foreach (var target in World.TowTargets)
                if (target is Drone drone && drone.IsDead && drone.CurrentRoom == room) yield return drone;
            // LooseEquipment can create a replica in this frame. Unity adds
            // it to TowManager in Start, after the guest can already see it.
            foreach (var item in DungeonManager.Instance.ShipUpgrades)
                if (item != null && item.ThisUpgrade != null && item.roomLocation == room &&
                    item.CanBeTowed && !item.IsBeingTowed) yield return item;
        }

        static int TakeLast(List<int> numbers)
        {
            int last = numbers[numbers.Count - 1];
            numbers.RemoveAt(numbers.Count - 1);
            return last;
        }

        static string Destination(ref PilotInput input, List<int> numbers, string target, out int destinationDrone)
        {
            destinationDrone = 0;
            var order = input.Command;
            if (order == Order.ShipScan && target == null)
            {
                input.Option = Option.All;
                return null;
            }
            if (order == Order.Navigate && target == null && numbers.Count > 0)
            {
                if (numbers.Count > 1 || input.Option == Option.All) destinationDrone = TakeLast(numbers);
                else if (Views.Mode == CameraMode.Drone) destinationDrone = NativePiloting.Selected?.Number ?? 0;
                if (destinationDrone == 0) return "Specify a destination drone or room.";
                var destination = OrderSyntax.Find(destinationDrone)?.CurrentRoom;
                if (destination == null || numbers.Contains(destinationDrone)) return "Specify a different destination drone.";
                input.Target = Array.FindIndex(World.Rooms, r => r.Native == destination);
                return input.Target < 0 ? "Unknown destination room." : null;
            }
            if (target == null) return "Specify a destination.";
            if (order == Order.Navigate && "home".StartsWith(target, StringComparison.Ordinal)) target = "home";
            input.Target = order == Order.Pry ? -1 : OrderSyntax.RoomIndex(target);
            if (input.Target < 0 && (order == Order.Navigate || order == Order.Pry))
            {
                input.Target = OrderSyntax.DoorIndex(World.FindDoor(target));
                if (order == Order.Navigate) input.Command = Order.NavigateDoor;
            }
            return input.Target < 0 ? "Unknown room or door." : null;
        }

        static string Drones(PilotInput input, List<int> numbers, int destinationDrone, List<PilotInput> requests)
        {
            var order = input.Command;
            var option = input.Option;
            bool multiple = order != Order.Tow && order != Order.TowEquipment && order != Order.Loot && order != Order.Destruct;
            bool all = multiple && option == Option.All && order != Order.Gather && order != Order.Pickup && order != Order.Repair;
            if (all || order == Order.Trap && option == Option.Detonate && numbers.Count == 0 && Views.Mode == CameraMode.Schematic)
            {
                if (numbers.Count > 0) return "Choose all or specific drones.";
                foreach (var d in World.Drones)
                    if (!d.Native.IsDead && d.Number != destinationDrone && HasUpgrade(d, order)) numbers.Add(d.Number);
                if (all) input.Option = Option.Default;
            }
            else if (numbers.Count == 0) numbers.Add(Operator(order));
            if (!multiple && numbers.Count > 1 || numbers.Count == 0 || numbers.Contains(0)) return "Specify a drone number.";
            for (int i = 0; i < numbers.Count; i++)
            {
                int drone = numbers[i];
                if (!Fleet(drone) || numbers.IndexOf(drone) != i) return "Select a valid drone once.";
                // Stock 'end' names all four slots, including empty ones.
                if (numbers.Count > 1 && World.FindDrone(drone)?.Native.IsDead != false) continue;
                input.OrderDrone = drone;
                // A second destruct cancels immediately. Never let a stale cancel arm a new fuse.
                if (order == Order.Destruct && option == Option.Default && OrderSyntax.Find(drone) is Drone unit &&
                    DroneFrame.DestructTime(unit) > 0) input.Option = Option.Off;
                requests.Add(input);
            }
            return requests.Count == 0 ? "No available drones." : null;
        }
    }
}
