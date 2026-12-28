using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class InterfaceOrders
    {
        static readonly MethodInfo touching = AccessTools.Method(typeof(InterfaceUpgrade), "GetTouchingTerminal");

        // The bare command also advances native story objectives. Let it run
        // unchanged, then distinguish an accepted approach from a refusal.
        internal static ActionResult Result(InterfaceUpgrade link, ExecutedCommand command, string argument)
        {
            if (ReferenceEquals(RouteFrame.PendingCommand(link.drone.brain), command)) return ActionResult.Success;
            var terminal = (DungeonTerminal)touching.Invoke(link, null);
            if (terminal == null) return ActionResult.Reject("No terminals nearby.");
            if (terminal.IsDead) return ActionResult.Reject("Interface is broken.");
            // Vanilla can list commands at an intact terminal without room power.
            if (argument == "list") return ActionResult.Success;
            if (!terminal.roomLocation.isPowered) return ActionResult.Reject("Interface is not powered.");
            return link.IsActivated == (argument != "off")
                ? ActionResult.Success : ActionResult.Reject("Interface did not respond.");
        }
    }
}
