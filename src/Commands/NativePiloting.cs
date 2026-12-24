using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal static class NativePiloting
    {
        internal static Session Game;

        internal static bool Predicting(Drone drone)
        {
            if (Game == null || Game.Hosting || !Game.AllReady || Game.Synchronizing || Game.Stage != Stage.Mission ||
                drone == null || drone.isBeingPulledOut || drone.IsInSpace ||
                !GuestControls.Manual || DroneManager.Instance.CurrentDrone != drone) return false;
            var input = Game.LocalInput;
            return input.Epoch == Game.Epoch && input.Drone == drone.DroneNumber && input.Buttons != 0 &&
                input.Revision == Game.Pilots.Revision(input.Drone) && Game.Pilots.Owner(input.Drone) == Game.Slot;
        }

        internal static SteeringInput Read(Drone drone)
        {
            if (Game == null) return SteeringInput.Native;
            int number = drone.DroneNumber;
            if (!Game.AllReady || Game.Synchronizing || Game.Stage != Stage.Mission ||
                number < 1 || number > PilotTable.Drones || Game.Pilots.Owner(number) < 0)
                return SteeringInput.Blocked;
            if (!Game.Hosting)
                return Predicting(drone) ? SteeringInput.Manual | SteeringInput.Predict |
                    (SteeringInput)(Game.LocalInput.Buttons & 15) : SteeringInput.Blocked;
            if (Authority.Replica) return SteeringInput.Blocked;
            int buttons = Game.Buttons(number, Time.realtimeSinceStartup);
            return SteeringInput.Manual | (SteeringInput)(buttons & 15);
        }
    }
}
