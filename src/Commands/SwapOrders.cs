using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Resolve native names locally. Only the two drones and slot numbers cross the network.
    internal static class SwapOrders
    {
        static readonly System.Reflection.MethodInfo targetDrone =
            AccessTools.Method(typeof(SwapDroneCommandHandler), "GetTargetDrone");

        internal static int Slot(Drone drone, string name)
        {
            if (name == null) return drone.Upgrades.FindIndex(u => u == null);
            if (!drone.ParseStringAsUpgrade(name, out var type, out _)) return -1;
            return drone.Upgrades.FindIndex(u => u != null && u.Definition.Type == type);
        }

        static string ParseSlots(string[] words, List<PilotInput> requests)
        {
            if (!int.TryParse(words[1], out int left) || left < 1 || left > PilotTable.Drones ||
                !int.TryParse(words[2], out int from) || from < 1 || from > 4 ||
                !int.TryParse(words[3], out int right) || right < 1 || right > 1024 || right == left ||
                !int.TryParse(words[4], out int to) || to < 1 || to > 4)
                return "Use swap [drone] [slot] [other drone] [slot].";
            requests.Add(new PilotInput { Command = Order.Swap, OrderDrone = left,
                SourceSlot = from, Target = right, TargetSlot = to });
            return null;
        }

        public static string Parse(string[] words, List<PilotInput> requests)
        {
            if (words.Length == 5) return ParseSlots(words, requests);
            var left = NativePiloting.Selected?.Native;
            if (Views.Mode != CameraMode.Drone || left == null) return "Select a drone to swap upgrades.";
            var numbers = new List<int>();
            var items = new List<string>();
            for (int i = 1; i < words.Length; i++)
            {
                if (int.TryParse(words[i], out int number)) numbers.Add(number);
                else items.Add(words[i]);
            }
            if (numbers.Count > 1 || numbers.Count == 1 && numbers[0] <= 0) return "Specify one target drone.";
            // Use the game's own nearest-drone, name-prefix and visible salvage rules.
            var command = new ExecutedCommand(new CommandDefinition("swap", ""), items, numbers, "swap");
            var args = new object[] { command, null };
            var right = (Drone)targetDrone.Invoke(new SwapDroneCommandHandler(left), args);
            if (right == null) return "No drones nearby.";
            items = (List<string>)args[1];
            if (items.Count == 0)
            {
                requests.Add(Request(left, -1, right, -1));
                return null;
            }
            if (items.Count > 2) return "Use swap [item] [optional item] [optional drone].";
            string first = items[0], second = items.Count == 2 ? items[1] : null;
            if (!left.ParseStringAsUpgrade(first, out _, out var matches) && matches.Count == 0)
            {
                first = second;
                second = items[0];
            }
            int from = Slot(left, first), to = Slot(right, second);
            if (from < 0 || to < 0) return "Check upgrade names and available space.";
            requests.Add(Request(left, from, right, to));
            return null;
        }

        static PilotInput Request(Drone left, int from, Drone right, int to) => new PilotInput {
            Command = Order.Swap, OrderDrone = left.DroneNumber, SourceSlot = from + 1,
            Target = right.DroneNumber, TargetSlot = to + 1
        };

        static bool Allowed(Session game, int number) =>
            number > PilotTable.Drones || game.Pilots.PermitsOrder(game.Slot, number, game.Pilots.Revision(number));

        internal static string Open(Session game, PilotInput input)
        {
            if (!Allowed(game, input.OrderDrone) || !Allowed(game, input.Target)) return "Another pilot controls that drone.";
            var left = OrderSyntax.Find(input.OrderDrone);
            var right = OrderSyntax.Find(input.Target);
            if (left == null || right == null || left.isMoving || right.isMoving ||
                !GameplayManager.Instance.AddUpgradeSwapWindowUI(left, right)) return "Cannot open the swap window.";
            DroneManager.Instance.swapUIShown = true;
            return "Select upgrades to swap.";
        }

        [HarmonyPatch(typeof(DroneSwapUi2), "SwapSpecifiedSlots")]
        internal static class Submit
        {
            static bool Prefix(int __0, int __1, DroneSwapDroneInfoPanel[] ____dronePanels)
            {
                var game = NativePiloting.Game;
                if (game == null) return true;
                var left = ____dronePanels[0].Drone;
                var right = ____dronePanels[1].Drone;
                if (left == null || right == null || !game.AllReady || game.Synchronizing || MissionControl.IsPaused ||
                    !left.IsDroneReachable(right)) return false;
                if (!Allowed(game, left.DroneNumber) || !Allowed(game, right.DroneNumber))
                {
                    MissionMessages.Local("Another pilot controls that drone.", ConsoleMessageType.Warning);
                    return false;
                }
                if (game.Hosting) return true;
                if (!GameSync.Active.controls.Enqueue(game, Request(left, __0, right, __1)))
                    MissionMessages.Local("Wait for pending orders.", ConsoleMessageType.Warning);
                return false;
            }
        }

        [HarmonyPatch(typeof(DroneSwapUi2), "Update")]
        internal static class Refresh
        {
            static bool Prefix(DroneSwapUi2 __instance, DroneSwapDroneInfoPanel[] ____dronePanels, DroneSwapUpgradeSlot[,] ____slots)
            {
                if (NativePiloting.Game?.Hosting != false) return true;
                var left = ____dronePanels[0].Drone;
                var right = ____dronePanels[1].Drone;
                if (left == null || right == null || !left.IsDroneReachable(right))
                {
                    DroneManager.Instance.HideUpgradeSwapUI();
                    return false;
                }
                for (int side = 0; side < 2; side++)
                {
                    var drone = ____dronePanels[side].Drone;
                    for (int i = 0; i < drone.NumberOfUpgradeSlots; i++)
                        if (____slots[i, side].Upgrade != drone.Upgrades[i])
                        {
                            __instance.SetDrones(left, right);
                            return true;
                        }
                }
                return true;
            }
        }
    }
}
