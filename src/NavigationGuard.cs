using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using DuskersAPI;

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

        internal static void Install(DuskersAPI.ModContext mod)
        {
            FleetMenus.Install(mod);
            mod.Patch(typeof(Actions));
            mod.Patch(typeof(Selection));
            mod.Patch(typeof(Launch));
            mod.Patch(typeof(StartMission));
            mod.Patch(typeof(LeaveMission));
        }

        static IEnumerable<MethodBase> Methods(Type type, params string[] names)
        {
            foreach (string name in names)
            {
                bool found = false;
                foreach (var method in AccessTools.GetDeclaredMethods(type))
                    if (method.Name == name) { found = true; yield return method; }
                if (!found) throw new MissingMethodException(type.Name, name);
            }
        }

        [HarmonyPatch]
        static class Actions
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var method in Methods(typeof(GalaxyMapManager), "BoardOrTravelButtonPressed",
                    "ExecuteBoardOrTravel", "ReadyButtonPressed", "BoardCurrentDungeon", "TravelToDungeon", "TravelToStarSystem",
                    "JumpButtonPressed", "StarGateJumpResult", "ExternalConfirmJump", "CancelButtonPressed", "ChoosePrevPreset", "ChooseNextPreset",
                    "PauseMenuReset", "PauseMenuFullReset")) yield return method;
                foreach (var method in Methods(typeof(GameplayManager), "PauseMenuResetVerify", "PauseMenuReset",
                    "PauseMenuFullReset", "PauseMenuSoftResetVerify", "PauseMenuSoftReset", "PauseMessageResetPressed"))
                    yield return method;
                foreach (var method in Methods(typeof(BoardingConfigUi), "BoardShip")) yield return method;
                foreach (var method in Methods(typeof(UniverseMapManager), "BeginJumpToGalaxy",
                    "BeginTravelMode", "JumpToHighlightedNode", "AttemptViewGalaxy")) yield return method;
            }

            [HarmonyPriority(Priority.First)]
            static bool Prefix() => HostAction;
        }

        [HarmonyPatch(typeof(GalaxyMapManager), "ReadyButtonPressed")]
        static class Launch
        {
            [HarmonyPriority(Priority.Last)]
            static bool Prefix()
            {
                if (Game == null || Applying || Game.Launching) return true;
                if (Game.Hosting && Game.Stage == Stage.Boarding && Game.AllReady && !Game.Finalizing)
                    Game.PrepareLaunch();
                return false;
            }
        }

        internal static bool Browse => Game != null && !Game.Hosting && Game.AllReady &&
            Game.Stage == Stage.Map && !Travel.IsMoving && !Boarding.Preparing && !Game.FollowHost &&
            Game.Views[Game.HostSlot] != CrewView.Travel;

        [HarmonyPatch]
        static class Selection
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var method in Methods(typeof(GalaxyMapManager), "SetSelectedDungeon",
                    "SetSelectedStarSystem", "SetMapState", "ShowStarSystemView",
                    "UpgradesButtonPressed", "ShipUpgradesButtonPressed", "ModificationsButtonPressed")) yield return method;
                foreach (var method in Methods(typeof(UniverseMapManager), "set_selectedViewNode",
                    "set_selectedTravelNode", "MoveToNodeTravelMode")) yield return method;
            }

            static bool Prefix(MethodBase __originalMethod) => HostAction || Browse || Map == null ||
                Map != GalaxyMapManager.Instance || Boarding.Preparing && Game.AllReady &&
                (__originalMethod.Name == "ShipUpgradesButtonPressed" || __originalMethod.Name == "ModificationsButtonPressed");
        }

        [HarmonyPatch(typeof(DungeonManager), "StartMission")]
        static class StartMission
        {
            static bool Prefix() => Game == null || Applying && Game.Stage == Stage.Exiting ||
                Game.AllReady && (Applying || Game.Hosting && !GameSync.Rebuilding);
        }

        [HarmonyPatch]
        static class LeaveMission
        {
            static IEnumerable<MethodBase> TargetMethods() =>
                Methods(typeof(DungeonManager), "ProcessCommandToLeaveDungeon", "BeginExit");

            [HarmonyPriority(Priority.First)]
            static bool Prefix() => HostAction;
        }
    }
}
