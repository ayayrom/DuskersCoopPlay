using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Protect the native action boundaries as well as the keyboard handlers. Leave
    // initialization and the game's travel animations running on every computer.
    internal static class NavigationGuard
    {
        internal static bool Applying;
        internal static GalaxyMapManager Map;
        static Session Game => NativePiloting.Game;
        internal static bool HostAction => Applying || Game == null || Game.Hosting && Game.AllReady && !GameSync.Rebuilding;

        internal static void Install(ModContext mod)
        {
            mod.Patch(typeof(CrewNavigation.BoardingWindow));
            mod.Patch(typeof(CrewNavigation.ReturnToLoadout));
            mod.Patch(typeof(BoardConfirmation));
            mod.Patch(typeof(FleetMenus.ExecuteKey));
            NativeActions.EditingFleet.Subscribe(mod, FleetMenus.Before);
            NativeActions.Navigating.Subscribe(mod, request =>
            {
                if (!request.IsCancelled && !Allow(request)) request.Cancel("Waiting for host approval.");
            });
        }

        // Keep the game's loadout checks and warning dialogs. On success vanilla
        // latches ReadyToBoard and destroys the map before calling ReadyButtonPressed
        // on the next frame. Co-op needs that map until the crew confirms the fleet.
        [HarmonyPatch]
        static class BoardConfirmation
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(BoardingConfigUi), "BoardShip", new[] { typeof(bool) });
                foreach (var method in AccessTools.GetDeclaredMethods(typeof(BoardingConfigUi)))
                    if (method.Name.StartsWith("<BoardShip>", StringComparison.Ordinal) && method.ReturnType == typeof(void))
                        yield return method;
            }

            static bool RequestLaunch()
            {
                if (Game == null) return false;
                if (Game.Hosting && HostAction && Boarding.Preparing && Game.Stage == Stage.Boarding && !Game.Finalizing)
                    AccessTools.Method(typeof(GalaxyMapManager), "ReadyButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                return true;
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
            {
                var code = new List<CodeInstruction>(instructions);
                var ready = AccessTools.PropertySetter(typeof(BoardingConfigUi), nameof(BoardingConfigUi.ReadyToBoard));
                int start = code.FindIndex(i => i.Calls(ready)) - 2;
                if (start < 0 || code[start].opcode != OpCodes.Ldarg_0 || !code[start + 1].LoadsConstant(1))
                    throw new InvalidOperationException("Cannot locate boarding confirmation.");
                var offline = generator.DefineLabel();
                var request = CodeInstruction.Call(typeof(BoardConfirmation), nameof(RequestLaunch)).MoveLabelsFrom(code[start]);
                code[start].labels.Add(offline);
                code.InsertRange(start, new[] { request, new CodeInstruction(OpCodes.Brfalse, offline), new CodeInstruction(OpCodes.Ret) });
                return code;
            }
        }

        internal static bool Browse => Game != null && !Game.Hosting && Game.AllReady &&
            Game.Stage == Stage.Map && !Travel.IsMoving && !Boarding.Preparing && !Game.FollowHost &&
            Game.Views[Game.HostSlot] != CrewView.Travel;

        static bool Allow(NavigationRequest request)
        {
            if (Game == null) return true;
            if (request.Action == NavigationAction.StartMission)
                return Applying && Game.Stage == Stage.Exiting ||
                    Game.AllReady && (Applying || Game.Hosting && !GameSync.Rebuilding);
            // Choosing a personal configuration panel explicitly leaves follow mode.
            if (!Applying && !Game.Hosting && Game.Stage == Stage.Map && Game.AllReady &&
                !Travel.IsMoving && !Boarding.Preparing && Game.Views[Game.HostSlot] != CrewView.Travel &&
                (request.Action == NavigationAction.Modifications || request.Action == NavigationAction.ShipUpgrades ||
                request.Action == NavigationAction.DroneUpgrades))
                Game.FollowHost = false;
            if (request.IsSelection)
                return HostAction || Browse || Map == null || Map != GalaxyMapManager.Instance ||
                    Boarding.Preparing && Game.AllReady && (request.Action == NavigationAction.ShipUpgrades ||
                    request.Action == NavigationAction.Modifications);
            if (!HostAction) return false;
            if (request.Action != NavigationAction.Launch || Applying || Game.Launching) return true;
            if (Game.Hosting && Game.Stage == Stage.Boarding && Game.AllReady && !Game.Finalizing)
            {
                request.DeferLaunch(() => Game.PrepareLaunch());
                return true;
            }
            return false;
        }
    }
}
