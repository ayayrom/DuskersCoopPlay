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
            { "open", Order.Open }, { "close", Order.Close }, { "toggle", Order.Toggle }, { "dock", Order.Dock },
            { "gather", Order.Gather }, { "tow", Order.Tow }, { "loot", Order.Loot },
            { "salvage", Order.Loot }, { "swap", Order.Swap }, { "generator", Order.Generator },
            { "scan", Order.Scan }, { "motion", Order.Motion }, { "shield", Order.Shield },
            { "stealth", Order.Stealth }, { "sonic", Order.Sonic }, { "interface", Order.Interface },
            { "turret", Order.Turret }, { "pry", Order.Pry }, { "teleport", Order.Teleport },
            { "repair", Order.Repair }, { "sensor", Order.Sensor }, { "lure", Order.Lure },
            { "trap", Order.Trap }, { "stun", Order.Stun }, { "mine", Order.Mine }, { "probe", Order.Probe },
            { "power", Order.Remote }, { "remote", Order.Remote }, { "reroute", Order.Reroute },
            { "transport", Order.Transport }, { "cannon", Order.Cannon }, { "overload", Order.Overload },
            { "decontaminate", Order.Decontaminate }, { "solder", Order.Solder }, { "soder", Order.Solder },
            { "destruct", Order.Destruct }, { "flag", Order.Flag }, { "pickup", Order.Pickup },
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
        static bool Slot(int number) => number >= 1 && number <= 4;

        static string Reroute(string[] words, List<PilotInput> requests)
        {
            if (words.Length < 2 || words.Length > 34) return "Use reroute [inlet room] [rooms or status].";
            int source = RoomIndex(words[1]);
            if (source < 0) return "Unknown inlet room.";
            var route = new List<int>();
            var mode = Option.Default;
            for (int i = 2; i < words.Length; i++)
            {
                var word = words[i];
                if (word == "status" && words.Length == 3) break;
                bool add = word.StartsWith("+"), remove = word.StartsWith("-");
                var action = add ? Option.On : remove ? Option.Off : Option.Default;
                if (route.Count > 0 && (mode == Option.Default) != (action == Option.Default))
                    return "Use either a replacement grid or signed changes.";
                mode = action;
                int room = RoomIndex(add || remove ? word.Substring(1) : word);
                if (room < 0 || room == source || route.Contains(room + 1) || route.Contains(-room - 1))
                    return "Specify each destination room once.";
                route.Add(remove ? -room - 1 : room + 1);
            }
            requests.Add(new PilotInput { Command = Order.Reroute, Target = source, Route = route.ToArray(),
                Option = route.Count == 0 ? Option.List : mode == Option.Default ? Option.Default : Option.On });
            return null;
        }

        static string Flag(string[] words, List<PilotInput> requests)
        {
            if (words.Length < 2) return "Specify rooms or clear.";
            if (words.Length == 2 && "clear".StartsWith(words[1], StringComparison.Ordinal))
            {
                requests.Add(new PilotInput { Command = Order.Flag, Target = -1 });
                return null;
            }
            for (int i = 1; i < words.Length; i++)
            {
                int room = RoomIndex(words[i]);
                if (room < 0 || requests.Exists(p => p.Target == room)) return "Unknown or repeated room.";
                requests.Add(new PilotInput { Command = Order.Flag, Target = room });
            }
            return null;
        }

        static string Doors(Order order, string[] words, int firstDoor, List<PilotInput> requests)
        {
            if (words.Length <= firstDoor) return "Specify a door or airlock.";
            bool confirm = words[words.Length - 1] == "confirm";
            bool group = order == Order.Open || order == Order.Close;
            if (words.Length == 2 && words[1] == "all" && group)
            {
                requests.Add(new PilotInput { Command = order, Option = Option.All });
                return null;
            }
            if (confirm && order == Order.Toggle) order = Order.Open;
            if (confirm && (words.Length != firstDoor + 2 || order != Order.Open)) return "Confirm one door at a time.";
            for (int i = firstDoor; i < words.Length - (confirm ? 1 : 0); i++)
            {
                var room = World.FindRoom(words[i]);
                if (room != null && group && !confirm)
                {
                    foreach (var adjacent in room.Doors)
                    {
                        // Room commands include the docked airlock. Closing also
                        // seals exterior airlocks, while opening must never vent.
                        if (order == Order.Open && adjacent.ExposesVacuum) continue;
                        int index = DoorIndex(adjacent);
                        if (index >= 0 && !requests.Exists(v => v.Target == index))
                            requests.Add(new PilotInput { Command = order, Target = index });
                    }
                    continue;
                }
                var door = World.FindDoor(words[i]);
                if (door == null || order == Order.Dock && (!door.IsAirlock || words.Length != 2)) return "Invalid door.";
                int id = DoorIndex(door);
                if (id < 0 || requests.Exists(v => v.Target == id)) return "Unknown or repeated door.";
                if ((order == Order.Open || order == Order.Toggle && door.State != DoorState.Open) &&
                    door.ExposesVacuum && !confirm)
                    return "Vacuum risk. To confirm, type open " + door.Label + " confirm";
                requests.Add(new PilotInput { Command = order, Target = id,
                    Option = confirm ? Option.Confirm : Option.Default });
            }
            return requests.Count > 0 ? null : "No eligible doors.";
        }

        public static string Parse(string text, Session session, List<PilotInput> requests)
        {
            var words = (text ?? "").Trim().ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;
            string verb = words[0];
            if (!names.ContainsKey(verb) && World.FindDoor(verb) == null)
            {
                var matches = Terminal.Predict(verb);
                if (matches.Length == 1 && names.ContainsKey(matches[0])) verb = matches[0];
            }
            if (verb == "alias" && words.Length == 1 && !AliasInput.CanEdit())
                return "Cannot edit the co-op alias.txt. Check that the file exists, is writable and is not locked.";
            if (verb == "help" || verb == "clear" || verb == "alias" || verb == "list" ||
                verb == "info" || verb == "status" || verb == "time" || verb == "degauss") return null;
            if (verb == "openall" || verb == "closeall")
            {
                if (words.Length > 1) return "Unexpected door argument.";
                verb = verb.Substring(0, verb.Length - 3);
                words = new[] { verb, "all" };
            }
            int firstDoor = 1;
            if (!names.TryGetValue(verb, out var order))
            {
                if (World.FindDoor(verb) == null)
                    return session.Hosting ? null : "Unknown or host-only command. Type coop for shared controls.";
                // Vanilla treats a list of door and airlock labels as one toggle command.
                order = Order.Toggle;
                firstDoor = 0;
            }
            if (order == Order.Reroute) return Reroute(words, requests);
            if (order == Order.Flag) return Flag(words, requests);
            if (order == Order.Open || order == Order.Close || order == Order.Toggle || order == Order.Dock)
                return Doors(order, words, firstDoor, requests);

            if (order == Order.Swap && words.Length != 5) return SwapOrders.Parse(words, requests);
            if (order == Order.Interface && words.Length >= 2 && words[1] == "list" &&
                (words.Length == 2 && Views.Mode == CameraMode.Schematic || words.Length == 3 && words[2] == "all"))
                return null; // Native local terminal directory.
            var numbers = new List<int>();
            string target = null;
            var option = Option.Default;
            for (int i = 1; i < words.Length; i++)
            {
                string token = words[i];
                // Native tow IDs can include spaces, for example Remote Power_2.
                // Resolve the entire name locally before sending an equipment ID.
                if (order == Order.Tow && target != null)
                {
                    target += " " + token;
                    continue;
                }
                if (int.TryParse(token, out int value))
                {
                    if (value < 1 || value > 1024) return "Invalid drone or slot number.";
                    numbers.Add(value);
                }
                else if (order == Order.Trap && "boom".StartsWith(token) && option == Option.Default)
                    option = Option.Detonate;
                else if (options.TryGetValue(token, out var flag))
                {
                    if (option != Option.Default) return "Specify one action.";
                    option = flag;
                }
                else if (target == null) target = token;
                else return "Specify one target.";
            }
            if (order == Order.Pickup && target != null && (option == Option.Default || option == Option.All) &&
                names.TryGetValue(target, out var dropper) && dropper >= Order.Sensor && dropper <= Order.Probe)
            {
                order = dropper;
                option = Option.Pickup;
                target = null;
            }
            var input = new PilotInput { Command = order, Option = option };
            if (target == "drop" && order >= Order.Sensor && order <= Order.Probe && option == Option.Default)
                target = null;
            if (order == Order.Repair && target != null)
            {
                if (target.Length > 32 || target.IndexOfAny(new[] { '|', '=', ':', '<', '>' }) >= 0)
                    return "Invalid repair ID.";
                input.RepairId = target;
                target = null;
            }
            if (order == Order.Destruct)
            {
                int seconds = 3;
                if (target != null && (!target.StartsWith("t") || !int.TryParse(target.Substring(1), out seconds) ||
                    seconds < 1 || seconds > 60)) return "Use destruct [drone] t1 through t60.";
                input.Target = seconds;
                target = null;
            }
            if (order == Order.Solder)
            {
                input.Target = target == null ? -1 : DoorIndex(World.FindDoor(target));
                if (input.Target < 0) return "Specify a door or airlock.";
                target = null;
            }
            if (order == Order.Transport) return TransportOrders.Parse(numbers, target, option, session, requests);
            if (order == Order.Remote && target == null && option == Option.Default)
                input.Option = Option.List;
            else if (order == Order.Remote || order == Order.Cannon || order == Order.Overload ||
                order == Order.Decontaminate)
            {
                input.Target = target == null ? -1 : RoomIndex(target);
                if (input.Target < 0) return "Specify a known room.";
                target = null;
            }
            if (order == Order.Swap)
            {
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
            int destinationDrone = 0;
            if (order == Order.Navigate && target == null && numbers.Count > 0)
            {
                if (numbers.Count > 1 || option == Option.All)
                {
                    destinationDrone = numbers[numbers.Count - 1];
                    numbers.RemoveAt(numbers.Count - 1);
                }
                else if (Views.Mode == CameraMode.Drone) destinationDrone = NativePiloting.Selected?.Number ?? 0;
                if (destinationDrone == 0) return "Specify a destination drone or room.";
                var destination = Find(destinationDrone)?.CurrentRoom;
                if (destination == null || numbers.Contains(destinationDrone)) return "Specify a different destination drone.";
                input.Target = Array.FindIndex(World.Rooms, r => r.Native == destination);
                if (input.Target < 0) return "Unknown destination room.";
            }
            else if (order == Order.Navigate || order == Order.Teleport || order == Order.Pry || order == Order.ShipScan && target != null)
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
            bool multiple = order != Order.Tow && order != Order.Loot && order != Order.Destruct;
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
            foreach (int drone in numbers)
            {
                if (!Fleet(drone) || requests.Exists(r => r.OrderDrone == drone)) return "Select a valid drone once.";
                // Stock 'end' names all four slots, including empty ones.
                if (numbers.Count > 1 && World.FindDrone(drone)?.Native.IsDead != false) continue;
                input.OrderDrone = drone;
                // A second destruct cancels immediately. Never let a stale cancel arm a new fuse.
                if (order == Order.Destruct && option == Option.Default && Find(drone) is Drone unit &&
                    DroneFrame.DestructTime(unit) > 0) input.Option = Option.Off;
                requests.Add(input);
            }
            return requests.Count == 0 ? "No available drones." : null;
        }
    }
}
