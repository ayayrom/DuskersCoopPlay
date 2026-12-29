using System.Collections.Generic;
using System.IO;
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

        [HarmonyPatch(typeof(Drone), nameof(Drone.Kill), typeof(bool), typeof(bool))]
        internal static class Disabled
        {
            static void Prefix(Drone __instance)
            {
                if (NativePiloting.Game?.Hosting != true || Authority.Replica || __instance.IsDead) return;
                if (!Gathering(__instance) && !busy(__instance)) return;
                EquipmentState.CancelGathering(__instance);
                if (__instance.brain != null) __instance.StopPriorNavigation();
            }
        }

        // Only a promoted host rebuilds this queue. Never serialize alias text,
        // unsubmitted input, another mod's commands or the host's lease objects.
        internal struct Pending
        {
            internal int Slot;
            internal PilotInput Input;
        }

        bool Authorized(Session current) => current != null && current == game && game.Players[slot] != null &&
            input.Ship == game.Ship && input.Epoch == game.Epoch &&
            game.Pilots.PermitsOrder(slot, input.OrderDrone, input.OrderRevision, input.OrderLease) &&
            (!input.HasDroneTarget || game.Pilots.PermitsOrder(slot, input.Target, input.TargetRevision, input.TargetLease));

        internal static void Write(BinaryWriter w, Drone drone)
        {
            var orders = queue(drone);
            var current = NativePiloting.Game;
            int count = 0;
            foreach (var command in orders)
                if (command is QueuedOrder order && order.Authorized(current)) count++;
            w.Size(count, PilotInput.MaxOrders);
            if (count == 0) return;
            foreach (var command in orders)
            {
                if (!(command is QueuedOrder order) || !order.Authorized(current)) continue;
                var next = order.input;
                // A pilot may have legitimately switched views since submission.
                next.OrderRevision = current.Pilots.Revision(next.OrderDrone);
                if (next.HasDroneTarget) next.TargetRevision = current.Pilots.Revision(next.Target);
                w.Write((byte)order.slot);
                next.WriteOrder(w);
            }
        }

        internal static Pending[] Read(BinaryReader r, int number)
        {
            int count = r.Size(PilotInput.MaxOrders);
            if (count == 0) return null;
            var pending = new Pending[count];
            for (int i = 0; i < count; i++)
            {
                int owner = r.ReadByte();
                var next = PilotInput.ReadOrder(r, default);
                if (owner >= PilotTable.Slots || !next.NeedsDrone || !next.Chained || next.OrderDrone != number)
                    throw new InvalidDataException("Invalid queued drone order.");
                pending[i] = new Pending { Slot = owner, Input = next };
            }
            return pending;
        }

        internal static void Resume(Session game, Pending[] pending)
        {
            if (pending == null) return;
            foreach (var order in pending)
            {
                var next = order.Input;
                if (next.HasDroneTarget && OrderSyntax.Find(next.Target) == null) continue;
                if (game.Players[order.Slot] == null || !game.Pilots.Reauthorize(order.Slot, ref next, game.Available)) continue;
                next.Ship = game.Ship;
                next.Epoch = game.Epoch;
                // Defer only if the preceding movement or gather was restored.
                // Never run an order directly during recovery.
                Defer(game, order.Slot, next);
            }
        }

        // Vanilla clears its movement flag at the pump and at each pile.
        // Let the gatherer finish the whole job before releasing follow-ups.
        [HarmonyPatch(typeof(GathererUpgrade), nameof(GathererUpgrade.Update))]
        internal static class GatherFinished
        {
            static void Prefix(GathererUpgrade __instance, bool ___isNavigatingToFuelPump, out bool __state)
            {
                var drone = __instance.drone;
                __state = false;
                if (NativePiloting.Game?.Hosting == false || Authority.Replica || drone == null) return;
                // Steering, timing out or starting another route leaves the
                // pump approach flag set. The native gatherer then waits forever.
                if (___isNavigatingToFuelPump && !drone.isPumpingFuel && drone.brain?.CurrentState != "MoveAndExecuteCommand")
                {
                    EquipmentState.CancelGathering(drone);
                    if (drone.IsUnderPlayerControl && busy(drone)) drone.StopPriorNavigation();
                    return;
                }
                __state = Gathering(drone);
            }

            static void Postfix(GathererUpgrade __instance, bool __state)
            {
                if (!__state) return;
                var drone = __instance.drone;
                if (drone == null || Gathering(drone) || busy(drone)) return;
                var pending = queue(drone);
                if (NativePiloting.Game == null ? pending.Count != 0 : pending.Exists(command => command is QueuedOrder))
                    drone.ArrivedAtDestination();
            }
        }

        // In solo play ExecuteCommandAfterState replays the chain at the pump
        // and at each pile. Native dispatch clears isGatheringLoot even before
        // checking whether to queue, then rejects navigation during pumping.
        static bool SoloCommand(Drone drone, ExecutedCommand command, bool chained, out bool gatherAll)
        {
            gatherAll = false;
            if (command?.GetType() != typeof(ExecutedCommand) || command.Command == null || drone.IsDead ||
                command.DroneNumbers?.Count > 0 && command.Command.CommandTarget != ConsoleCommandTarget.OtherDrone)
                return true;

            string name = command.Command.CommandNameLower;
            if (chained && Gathering(drone))
            {
                if (drone.QueryAvailableCommands().Exists(c => c?.CommandNameLower == name))
                {
                    queue(drone).Add(new ExecutedCommand(command));
                    command.Handled = command.Queued = true;
                }
                return false;
            }

            // The gatherer clears the shared argument list during dispatch.
            var args = command.Arguments;
            gatherAll = !drone.isPumpingFuel && (name == "gather" || name == "pickup") &&
                args?.Count > 0 && string.Equals(args[args.Count - 1], "all", System.StringComparison.OrdinalIgnoreCase);
            return true;
        }

        static bool Prefix(Drone __instance, ExecutedCommand __0, bool __1, out bool __state)
        {
            __state = false;
            if (!(__0 is QueuedOrder next))
                return NativePiloting.Game != null || SoloCommand(__instance, __0, __1, out __state);
            if (next.game == NativePiloting.Game && __instance.DroneNumber == next.input.OrderDrone &&
                next.game.CanApplyOrder(next.slot, next.input))
                OrderExecution.Apply(next.game, next.slot, next.input);
            return false;
        }

        static void Postfix(Drone __instance, ExecutedCommand __0, bool __state)
        {
            if (__state && __0.Handled && !__0.Queued)
                EquipmentState.KeepGathering(__instance.GetUpgrade(DroneUpgradeType.Gatherer));
        }
    }
}
