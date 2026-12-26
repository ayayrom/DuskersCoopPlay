using System;
using System.Collections.Generic;
using DuskersAPI;

namespace CoopPlay
{
    internal static class TransportOrders
    {
        public static string Parse(List<int> numbers, string target, Option option, Session game, List<PilotInput> requests)
        {
            if (target == null && numbers.Count == 0 && (option == Option.Default || option == Option.List))
            {
                requests.Add(new PilotInput { Command = Order.Transport, Option = Option.List });
                return null;
            }
            if (option != Option.Default && option != Option.All) return "Invalid transport option.";
            int anchor = 0;
            RoomHandle destination;
            if (target == null)
            {
                if (numbers.Count < (option == Option.All ? 1 : 2)) return "Specify a room or destination drone.";
                anchor = numbers[numbers.Count - 1];
                numbers.RemoveAt(numbers.Count - 1);
                destination = World.FindDrone(anchor)?.Room;
            }
            else destination = target == "home" ? World.BoardingRoom : World.FindRoom(target);
            if (destination == null) return "Unknown transport destination.";
            if (option == Option.All)
            {
                if (numbers.Count != 0) return "Choose all or specific drones.";
                foreach (var drone in World.Drones)
                    if (drone.Number != anchor && !drone.Native.IsDead && drone.Room?.Native != destination.Native)
                        numbers.Add(drone.Number);
            }
            else if (numbers.Count == 0 && Views.Mode == CameraMode.Drone && NativePiloting.Selected is DroneHandle selected)
                numbers.Add(selected.Number);
            if (numbers.Count == 0) return "Specify drones to transport.";
            var revisions = new int[PilotTable.Drones];
            for (int i = 0; i < revisions.Length; i++) revisions[i] = -1;
            foreach (int number in numbers)
            {
                if (number < 1 || number > revisions.Length || number == anchor || revisions[number - 1] >= 0)
                    return "Select each passenger once.";
                revisions[number - 1] = game.Pilots.Revision(number);
            }
            requests.Add(new PilotInput { Command = Order.Transport, PassengerRevisions = revisions,
                Target = Array.FindIndex(World.Rooms, r => r.Native == destination.Native) });
            return null;
        }

        public static ActionResult Execute(PilotInput input)
        {
            if (!ShipSystems.Working(ShipUpgradeType.Transporter)) return ActionResult.Reject("Working transporter required.");
            var passengers = new List<int>();
            var args = new List<string>();
            if (input.Option != Option.List)
            {
                var rooms = World.Rooms;
                if (input.Option != Option.Default || input.Target < 0 || input.Target >= rooms.Length ||
                    input.PassengerRevisions == null) return ActionResult.Reject("Invalid transport order.");
                var destination = rooms[input.Target];
                var signals = ShipSystems.Destinations;
                if (!ShipSystems.TransportReady || !Array.Exists(signals, r => r.Native == destination.Native))
                    return ActionResult.Reject("Transporter recharging or no destination signal.");
                for (int i = 0; i < PilotTable.Drones; i++)
                {
                    if (input.PassengerRevisions[i] < 0) continue;
                    var drone = World.FindDrone(i + 1);
                    if (drone == null || drone.IsSalvage || drone.Native.IsDead || drone.Native.IsBeingTowed ||
                        drone.Native.IsBeingSwapped || drone.Native.IsInSpace || drone.Native.isBeingPulledOut ||
                        drone.Native.IsUnderShipControl || drone.Native.isPumpingFuel || drone.Native.IsStunned ||
                        drone.Native.InterfaceDisconnected || !Array.Exists(signals, r => r.Native == drone.Room?.Native))
                        return ActionResult.Reject("Drone " + (i + 1) + " unavailable or without a signal.");
                    if (drone.Room.Native != destination.Native) passengers.Add(i + 1);
                }
                if (passengers.Count == 0) return ActionResult.Reject("No drones to transport.");
                if (passengers.Count == 1) return ShipSystems.Transport(World.FindDrone(passengers[0]), destination);
                args.Add(destination.Native.Label);
            }
            // Dispatch the whole group before the first jump starts the shared cooldown.
            var command = new ExecutedCommand(new CommandDefinition("transport", ""), args, passengers, "transport");
            ShipSystems.Get(ShipUpgradeType.Transporter).ExecuteCommand(command, false);
            return command.Handled ? ActionResult.Success : ActionResult.Reject("Transport rejected.");
        }
    }
}
