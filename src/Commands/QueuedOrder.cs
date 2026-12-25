using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Let vanilla own the queue, including arrival, approach, manual override
    // and stop. Only the validated order travels with the drone, never alias text.
    [HarmonyPatch(typeof(Drone), nameof(Drone.ExecuteCommand), typeof(ExecutedCommand), typeof(bool))]
    internal sealed class QueuedOrder : ExecutedCommand
    {
        static readonly AccessTools.FieldRef<Drone, bool> busy =
            AccessTools.FieldRefAccess<Drone, bool>("currentlyProcessingACommand");
        static readonly AccessTools.FieldRef<Drone, List<ExecutedCommand>> queue =
            AccessTools.FieldRefAccess<Drone, List<ExecutedCommand>>("queuedCommands");

        readonly Session game;
        readonly int slot;
        readonly PilotInput input;

        QueuedOrder(Session game, int slot, PilotInput input)
            : base(new CommandDefinition("coop", ""), new List<string>(), new List<int>(), "coop")
        {
            this.game = game;
            this.slot = slot;
            this.input = input;
        }

        internal static bool Defer(Session game, int slot, PilotInput input)
        {
            if (!input.NeedsDrone) return false;
            var drone = World.FindDrone(input.OrderDrone)?.Native;
            if (drone == null || drone.IsDead || drone.IsInSpace) return false;
            var pending = queue(drone);
            if (!input.Chained)
            {
                if (!drone.isPumpingFuel || input.Command == Order.Stop)
                    pending.RemoveAll(command => command is QueuedOrder);
                return false;
            }
            if (!busy(drone) && !Gathering(drone)) return false;
            if (pending.Count < PilotInput.MaxOrders) pending.Add(new QueuedOrder(game, slot, input));
            else game.Notify(slot, new WorldEvent(EventKind.CommandResult, slot: slot, position: 1,
                message: "Too many pending orders for this drone."));
            return true;
        }

        static bool Gathering(Drone drone) => drone.isPumpingFuel || drone.isGatheringLoot;

        // Vanilla clears its movement flag at the pump and at each pile.
        // Let the gatherer finish the whole job before releasing follow-ups.
        [HarmonyPatch(typeof(GathererUpgrade), nameof(GathererUpgrade.Update))]
        internal static class GatherFinished
        {
            static void Prefix(GathererUpgrade __instance, out bool __state)
            {
                __state = NativePiloting.Game?.Hosting == true && __instance.drone != null &&
                    Gathering(__instance.drone);
            }

            static void Postfix(GathererUpgrade __instance, bool __state)
            {
                if (!__state) return;
                var drone = __instance.drone;
                if (drone == null || Gathering(drone) || busy(drone)) return;
                if (queue(drone).Exists(command => command is QueuedOrder)) drone.ArrivedAtDestination();
            }
        }

        static bool Prefix(Drone __instance, ExecutedCommand __0)
        {
            if (!(__0 is QueuedOrder next)) return true;
            if (next.game == NativePiloting.Game && __instance.DroneNumber == next.input.OrderDrone &&
                next.game.CanApplyOrder(next.slot, next.input))
                OrderExecution.Apply(next.game, next.slot, next.input);
            return false;
        }
    }
}
