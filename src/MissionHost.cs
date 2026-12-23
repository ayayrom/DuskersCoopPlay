using System;
using System.Collections.Generic;
using DuskersAPI;

namespace CoopPlay
{
    internal sealed class MissionHost
    {
        readonly DroneHandle pilot;
        string status = "Awaiting orders";

        public MissionHost()
        {
            pilot = World.SelectedDrone;
            if (pilot == null || !Active)
                throw new InvalidOperationException("Select an active drone during a mission to host.");
        }

        // Bind the invitation to a live object, even if the host renumbers the fleet.
        public bool Active
        {
            get
            {
                var mission = Mission.Current;
                if (mission == null || !mission.HasStarted || mission.IsExiting ||
                    !pilot.IsCurrent || pilot.IsSalvage) return false;
                var drone = pilot.Snapshot();
                return !drone.IsDead && !drone.IsDisabled && !pilot.InSpace;
            }
        }

        public int Number => pilot.IsCurrent ? pilot.Number : 0;

        static bool Visible(RoomHandle room) => room.IsDiscovered || room.IsBoardingVessel;

        string Apply(Request request, RoomHandle[] rooms)
        {
            if (MissionControl.IsPaused) return "Paused by host";
            ActionResult result;
            string message;
            switch (request.Order)
            {
                case Order.Navigate:
                    var destination = Array.Find(rooms, r => r.InstanceId == request.RoomId && Visible(r));
                    if (destination == null) return "Unknown destination";
                    result = pilot.Follow(new RouteStop(destination, doorTimeout: 8));
                    message = "Route set to " + destination.Label;
                    break;
                case Order.Stop:
                    result = pilot.CancelMovement();
                    message = "Route cancelled";
                    break;
                case Order.GeneratorOn:
                case Order.GeneratorOff:
                    bool enable = request.Order == Order.GeneratorOn;
                    result = pilot.Generator(enable);
                    message = enable ? "Generator on requested" : "Generator off requested";
                    break;
                default: return "Unknown order";
            }
            return result.Succeeded ? message : result.Reason;
        }

        public Board Update(Request request)
        {
            var rooms = World.Rooms;
            if (request.Order != Order.Idle) status = Apply(request, rooms);
            var map = new List<RoomView>();
            foreach (var room in rooms)
            {
                if (!Visible(room)) continue;
                var bounds = room.Bounds;
                map.Add(new RoomView {
                    Id = room.InstanceId, Label = room.Label, Powered = room.IsPowered,
                    X = bounds.center.x, Y = bounds.center.y, Width = bounds.size.x, Height = bounds.size.y
                });
            }

            var fleet = new List<DroneView>();
            foreach (var drone in World.Drones)
            {
                var point = drone.Position;
                fleet.Add(new DroneView {
                    Number = drone.Number, Name = drone.Name, X = point.x, Y = point.y,
                    Health = drone.Health, MaxHealth = drone.MaxHealth, Assigned = drone.InstanceId == pilot.InstanceId
                });
            }
            var location = pilot.Room;
            string movement = pilot.MovementState;
            if (movement == "WaitingForDoor") movement = "Waiting for door";
            if (movement == "NavigatingPath") movement = "Navigating";
            return new Board {
                Activity = (location != null && Visible(location) ? location.Label : "Transit") + "   /   " + movement,
                Paused = MissionControl.IsPaused, Status = status, Rooms = map.ToArray(), Drones = fleet.ToArray()
            };
        }
    }
}
