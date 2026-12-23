using System;
using System.Collections.Generic;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class GuestControls
    {
        readonly Queue<PilotInput> orders = new Queue<PilotInput>();
        static int Ship => GlobalSettings.GameState?.ThePlayer?.CurrentDockedDungeon?.InternalId ?? 0;
        public void Clear() => orders.Clear();

        internal static bool Manual => Controls.Focus == InputLayer.Mission &&
            Views.Mode == CameraMode.Drone && !CommonMethods.AnyModifierKeysPressed() && !MissionControl.IsPaused;

        public PilotInput Read()
        {
            if (!World.IsLoaded || !GlobalSettings.MissionStarted || Mission.Current.IsExiting)
            {
                Clear();
                return new PilotInput { Ship = Ship };
            }
            var input = orders.Count > 0 && !MissionControl.IsPaused ? orders.Dequeue() : new PilotInput { Ship = Ship };
            var drone = World.SelectedDrone;
            if (Views.Mode == CameraMode.Drone && drone != null && drone.Number >= 1 &&
                drone.Number <= PilotTable.Drones && !drone.Native.IsDead)
            {
                input.Drone = drone.Number;
                if (Manual)
                    input.Buttons = (Input.GetButton("Up") ? 1 : 0) | (Input.GetButton("Down") ? 2 : 0) |
                        (Input.GetButton("Left") ? 4 : 0) | (Input.GetButton("Right") ? 8 : 0);
            }
            return input;
        }

        // Convert a small subset of native console commands to typed requests locally.
        // No command line received from the network is ever executed.
        public void Command(CommandExecution command)
        {
            string[] words = command.Text.Trim().ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0] == "help" || words[0] == "clear") return;
            var input = new PilotInput { Ship = Ship, OrderDrone = World.SelectedDrone?.Number ?? 0 };
            string arg = "";
            bool explicitDrone = false;
            for (int i = 1; i < words.Length; i++)
            {
                int number;
                if (int.TryParse(words[i], out number))
                {
                    if (explicitDrone) { command.Cancel("Specify one drone per order."); return; }
                    input.OrderDrone = number;
                    explicitDrone = true;
                }
                else if (arg == "") arg = words[i];
                else { command.Cancel("Specify one target per order."); return; }
            }
            if (words[0] == "navigate" || words[0] == "nav")
            {
                var room = World.FindRoom(arg);
                if (room != null && (room.IsDiscovered || room.IsBoardingVessel))
                {
                    input.Command = Order.Navigate;
                    input.Target = Array.FindIndex(World.Rooms, x => x.InstanceId == room.InstanceId);
                }
            }
            else if (words[0] == "stop" && arg == "") input.Command = Order.Stop;
            else if (words[0] == "generator" && (arg == "on" || arg == "off"))
                input.Command = arg == "on" ? Order.GeneratorOn : Order.GeneratorOff;
            else
            {
                var door = World.FindDoor(words[0] == "open" || words[0] == "close" ? arg : words[0]);
                if (door != null && (!door.IsAirlock || door.IsDocked))
                {
                    input.OrderDrone = 0;
                    input.Target = Array.FindIndex(World.Doors, x => x.InstanceId == door.InstanceId);
                    input.Command = words[0] == "open" || (words[0] != "close" && door.State == DoorState.Closed)
                        ? Order.Open : Order.Close;
                }
            }
            if (input.Command == Order.None || input.OrderDrone < 0 || input.OrderDrone > 4 ||
                (input.OrderDrone == 0 && input.Command < Order.Open))
                command.Cancel("Host only or invalid target. Use navigate, stop, generator on/off or a door.");
            else if (orders.Count >= 8) command.Cancel("Wait for pending orders.");
            else
            {
                orders.Enqueue(input);
                command.Cancel("Order sent to host.");
            }
        }

        public static void Apply(PilotInput input)
        {
            if (!World.IsLoaded || Ship != input.Ship || MissionControl.IsPaused ||
                !Mission.Current.HasStarted || Mission.Current.IsExiting) return;
            if (input.Command == Order.Open || input.Command == Order.Close)
            {
                var doors = World.Doors;
                if (input.Target < 0 || input.Target >= doors.Length) return;
                var door = doors[input.Target];
                if ((door.IsAirlock && !door.IsDocked) ||
                    !Array.Exists(door.Rooms, r => r.IsDiscovered || r.IsBoardingVessel)) return;
                if (input.Command == Order.Open) door.Open();
                else door.Close();
                return;
            }

            var drone = World.FindDrone(input.OrderDrone);
            if (drone == null || drone.Native.IsDead || drone.IsSalvage) return;
            switch (input.Command)
            {
                case Order.Navigate:
                    var rooms = World.Rooms;
                    if (input.Target >= 0 && input.Target < rooms.Length &&
                        (rooms[input.Target].IsDiscovered || rooms[input.Target].IsBoardingVessel))
                        drone.Navigate(rooms[input.Target]);
                    return;
                case Order.Stop: drone.CancelMovement(); return;
                case Order.GeneratorOn: drone.Generator(true); return;
                case Order.GeneratorOff: drone.Generator(false); return;
            }
        }
    }
}
