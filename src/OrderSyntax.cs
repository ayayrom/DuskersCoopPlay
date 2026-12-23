using System;
using System.Collections.Generic;
using DuskersAPI;

namespace CoopPlay
{
    // Parse names and shortcuts on the sender. Only enum values, numbered slots
    // and references into this mission are allowed onto the input stream.
    internal static class OrderSyntax
    {
        static readonly Dictionary<string, Order> names = new Dictionary<string, Order> {
            { "navigate", Order.Navigate }, { "nav", Order.Navigate }, { "stop", Order.Stop },
            { "open", Order.Open }, { "close", Order.Close }, { "dock", Order.Dock },
            { "gather", Order.Gather }, { "tow", Order.Tow }, { "loot", Order.Loot },
            { "salvage", Order.Loot }, { "swap", Order.Swap }, { "generator", Order.Generator },
            { "scan", Order.Scan }, { "motion", Order.Motion }, { "shield", Order.Shield },
            { "stealth", Order.Stealth }, { "sonic", Order.Sonic }, { "interface", Order.Interface },
            { "turret", Order.Turret }, { "pry", Order.Pry }, { "teleport", Order.Teleport },
            { "repair", Order.Repair }, { "sensor", Order.Sensor }, { "lure", Order.Lure },
            { "trap", Order.Trap }, { "stun", Order.Stun }, { "mine", Order.Mine }, { "probe", Order.Probe },
            { "survey", Order.Survey }, { "shipscan", Order.ShipScan }, { "defense", Order.Defense }
        };
        static readonly Dictionary<string, Option> options = new Dictionary<string, Option> {
            { "on", Option.On }, { "off", Option.Off }, { "all", Option.All }, { "list", Option.List },
            { "pickup", Option.Pickup }, { "pick", Option.Pickup }, { "detonate", Option.Detonate },
            { "safety", Option.Safety }, { "confirm", Option.Confirm }
        };

        static int RoomIndex(string word)
        {
            var room = word == "home" ? World.BoardingRoom : World.FindRoom(word);
            return room == null ? -1 : Array.FindIndex(World.Rooms, r => r.Native == room.Native);
        }

        static int DoorIndex(DoorHandle door) => door == null ? -1 :
            Array.FindIndex(World.Doors, d => d.Native == door.Native);

        internal static Drone Find(int number)
        {
            var manager = DroneManager.Instance;
            return manager.dronesList.Find(d => d != null && d.DroneNumber == number) ??
                manager.LootableDronesList.Find(d => d != null && d.DroneNumber == number);
        }

        static int Operator(Order order, Session session)
        {
            var selected = World.SelectedDrone;
            if (Views.Mode == CameraMode.Drone && selected != null) return selected.Number;
            var type = OrderExecution.Upgrade(order);
            int other = 0;
            foreach (var drone in World.Drones)
            {
                if (drone.Native.IsDead || drone.Number < 1 || drone.Number > PilotTable.Drones ||
                    type != DroneUpgradeType.Undefined && drone.Upgrade(type) == null) continue;
                int owner = session.Pilots.Owner(drone.Number);
                if (owner == session.Slot || owner < 0) return drone.Number;
                if (other == 0) other = drone.Number;
            }
            return other;
        }

        static bool Fleet(int number) => number >= 1 && number <= PilotTable.Drones;
        static bool Slot(int number) => number >= 1 && number <= 4;

        public static string Parse(string text, Session session, List<PilotInput> requests)
        {
            var words = (text ?? "").Trim().ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;
            string verb = words[0];
            if (verb == "help" || verb == "clear" || verb == "alias" || verb == "list") return null;
            if (verb == "openall" || verb == "closeall")
            {
                if (words.Length > 1) return "Unexpected door argument.";
                verb = verb.Substring(0, verb.Length - 3);
                words = new[] { verb, "all" };
            }
            if (!names.TryGetValue(verb, out var order))
            {
                var shortcut = World.FindDoor(verb);
                if (shortcut == null)
                    return session.Hosting ? null : "Unknown or host-only command. Type coop for shared controls.";
                order = shortcut.State == DoorState.Open ? Order.Close : Order.Open;
                words = words.Length == 2 && words[1] == "confirm" ? new[] { "open", verb, "confirm" } :
                    words.Length == 1 ? new[] { "door", verb } : new string[0];
            }
            if (order == Order.Open || order == Order.Close || order == Order.Dock)
            {
                if (words.Length < 2) return "Specify a door or airlock.";
                bool confirm = words[words.Length - 1] == "confirm";
                if (words.Length == 2 && words[1] == "all" && order != Order.Dock)
                {
                    requests.Add(new PilotInput { Command = order, Option = Option.All });
                    return null;
                }
                if (confirm && (words.Length != 3 || order != Order.Open)) return "Confirm one door at a time.";
                for (int i = 1; i < words.Length - (confirm ? 1 : 0); i++)
                {
                    var door = World.FindDoor(words[i]);
                    if (door == null || order == Order.Dock && (!door.IsAirlock || words.Length != 2)) return "Invalid door.";
                    int id = DoorIndex(door);
                    if (id < 0 || requests.Exists(v => v.Target == id)) return "Unknown or repeated door.";
                    if (order == Order.Open && door.ExposesVacuum && !confirm)
                        return "Vacuum risk. To confirm, type open " + door.Label + " confirm";
                    requests.Add(new PilotInput { Command = order, Target = id,
                        Option = confirm ? Option.Confirm : Option.Default });
                }
                return null;
            }

            var numbers = new List<int>();
            string target = null;
            var option = Option.Default;
            for (int i = 1; i < words.Length; i++)
            {
                string token = words[i];
                if (int.TryParse(token, out int value))
                {
                    if (value < 1 || value > 1024) return "Invalid drone or slot number.";
                    numbers.Add(value);
                }
                else if (options.TryGetValue(token, out var flag))
                {
                    if (option != Option.Default) return "Specify one action.";
                    option = flag;
                }
                else if (target == null) target = token;
                else return "Specify one target.";
            }
            var input = new PilotInput { Command = order, Option = option };
            if (order == Order.Swap)
            {
                if (session.Hosting && numbers.Count < 4) return null; // Native exchange window.
                if (numbers.Count != 4 || !Fleet(numbers[0]) || !Slot(numbers[1]) || !Slot(numbers[3]) ||
                    option != Option.Default || target != null) return "Use swap [drone] [slot] [other drone] [slot].";
                input.OrderDrone = numbers[0];
                input.SourceSlot = numbers[1];
                input.Target = numbers[2];
                input.TargetSlot = numbers[3];
                requests.Add(input);
                return null;
            }
            if (order == Order.Loot)
            {
                if (numbers.Count < 1 || numbers.Count > 2 || option != Option.Default)
                    return "Use loot [optional drone] [optional upgrade] [target drone].";
                input.Target = numbers[numbers.Count - 1];
                numbers.RemoveAt(numbers.Count - 1);
                if (target != null)
                {
                    var source = Find(input.Target);
                    if (source == null) return "Unknown salvage drone.";
                    input.SourceSlot = source.Upgrades.FindIndex(u => u != null &&
                        string.Equals(u.CommandValue, target, StringComparison.OrdinalIgnoreCase)) + 1;
                    if (!Slot(input.SourceSlot)) return "Upgrade unavailable on that drone.";
                    target = null;
                }
                else input.Option = Option.List;
            }
            if (order == Order.Tow)
            {
                if (numbers.Count == 2 || numbers.Count == 1 && (!Fleet(numbers[0]) || Find(numbers[0])?.IsDead == true))
                {
                    input.Target = numbers[numbers.Count - 1];
                    numbers.RemoveAt(numbers.Count - 1);
                }
                if (target != null)
                {
                    if (input.Target != 0) return "Specify one tow target.";
                    string name = target;
                    var unit = DroneManager.Instance.LootableDronesList.Find(d => d != null &&
                        string.Equals(d.DroneName, name, StringComparison.OrdinalIgnoreCase));
                    if (unit != null) input.Target = unit.DroneNumber;
                    else
                    {
                        var item = DungeonManager.Instance.ShipUpgrades.Find(u => u != null && u.ThisUpgrade != null &&
                            (string.Equals(u.ThisUpgrade.Name, name, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(u.TowId, name, StringComparison.OrdinalIgnoreCase)));
                        if (item == null) return "Unknown tow target.";
                        input.Command = Order.TowEquipment;
                        input.Target = item.ThisUpgrade.Id;
                    }
                    target = null;
                }
            }
            if (order == Order.Navigate || order == Order.Teleport || order == Order.Pry || order == Order.ShipScan && target != null)
            {
                if (target == null) return "Specify a destination.";
                input.Target = order == Order.Pry ? -1 : RoomIndex(target);
                if (input.Target < 0 && (order == Order.Navigate || order == Order.Pry))
                {
                    input.Target = DoorIndex(World.FindDoor(target));
                    if (order == Order.Navigate) input.Command = Order.NavigateDoor;
                }
                if (input.Target < 0) return "Unknown room or door.";
                target = null;
            }
            else if (order == Order.ShipScan) input.Option = Option.All;
            if (target != null) return "Unexpected target.";
            if (!input.NeedsDrone)
            {
                if (numbers.Count != 0) return "This command does not take a drone number.";
                requests.Add(input);
                return null;
            }
            bool route = order == Order.Navigate || order == Order.Stop;
            if (route && option == Option.All)
            {
                if (numbers.Count > 0) return "Choose all or specific drones.";
                foreach (var d in World.Drones) if (!d.Native.IsDead) numbers.Add(d.Number);
                input.Option = Option.Default;
            }
            else if (numbers.Count == 0) numbers.Add(Operator(order, session));
            if (!route && numbers.Count > 1 || numbers.Count == 0) return "Specify one drone.";
            foreach (int drone in numbers)
            {
                if (!Fleet(drone) || requests.Exists(r => r.OrderDrone == drone)) return "Select a valid drone once.";
                input.OrderDrone = drone;
                requests.Add(input);
            }
            return null;
        }
    }
}
