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
            mod.Patch(typeof(CrewNavigation.ManualVisibility));
            mod.Patch(typeof(TradeStock.StoredOrder));
            mod.Patch(typeof(BoardConfirmation));
            mod.Patch(typeof(OrbitLines));
            mod.Patch(typeof(StoryScan));
            SystemPreview.Install(mod);
            mod.Patch(typeof(ScannerWear));
            mod.Patch(typeof(Constellations.Load));
            mod.Patch(typeof(Constellations.Edit));
            MapDisplay.Install(mod);
            mod.Patch(typeof(FleetMenus.ExecuteKey));
            NativeActions.EditingFleet.Subscribe(mod, FleetMenus.Before);
            Travel.Arrived.Subscribe(mod, plan =>
            {
                // A mod can select a reachable system before the map has
                // scanned it. Animated travel then records zero at departure.
                // The arrival scan has assigned the real ID by this point.
                if (Game?.Hosting != true || Applying || !plan.IsSystemJump || plan.System.Id <= 0 ||
                    GalaxySaveFile.GetLastEntryStarSystemPath() != 0) return;
                var path = Maps.VisitHistory;
                path[path.Length - 1] = plan.System.Id;
                GalaxySaveFile.BeginBatch();
                try { StarChart.SetPath(path); }
                finally { GalaxySaveFile.EndBatch(); }
            });
            Trading.Requested.Subscribe(mod, request =>
            {
                if (!HostAction) request.Cancel("The host manages trading.");
            });
            NativeActions.Navigating.Subscribe(mod, request =>
            {
                if (!request.IsCancelled && !Allow(request)) request.Cancel("Waiting for host approval.");
            });
        }

        // A local scan, installation or jump can age the scanner and even
        // move it to cargo. Only the host rolls the wear and answers the
        // native dialog. Guests see the same warning through the fleet HUD.
        [HarmonyPatch(typeof(Inventory), nameof(Inventory.AgeInventoryItems), new[] { typeof(int), typeof(bool) })]
        static class ScannerWear
        {
            static bool Prefix() => Game == null || Game.Hosting && !GameSync.Rebuilding;

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions,
                    AccessTools.Method(typeof(DialogUI), nameof(DialogUI.ShowDialog),
                        new[] { typeof(string), typeof(string), typeof(DialogUI.Options) }),
                    AccessTools.Method(typeof(ScannerWear), nameof(Warn)));

            static void Warn(DialogUI dialog, string title, string message, DialogUI.Options options)
            {
                dialog.ShowDialog(title, message, options);
                var game = Game;
                if (game?.Hosting != true) return;
                int host = game.HostSlot;
                var notice = new WorldEvent(EventKind.FleetChange, slot: host,
                    message: Protocol.Line(game.Players[host] + " reports " + message));
                for (int i = 0; i < game.Players.Length; i++)
                    if (i != host) game.Notify(i, notice);
            }
        }

        // Opening a system can complete Super-Predator and enqueue a log.
        // Guest browsing and replayed map transitions are local views only.
        [HarmonyPatch(typeof(GalaxyMapManager), "ShowStarSystemView")]
        static class StoryScan
        {
            static bool Active(string objective, string step) =>
                (Game == null || Game.Hosting && !GameSync.Rebuilding) &&
                ObjectiveManual.IsObjectiveStepActive(objective, step);

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions,
                    AccessTools.Method(typeof(ObjectiveManual), nameof(ObjectiveManual.IsObjectiveStepActive)),
                    AccessTools.Method(typeof(StoryScan), nameof(Active)));
        }

        // Star systems can be opened in a different order on each machine.
        // Keep the native range and line styles, with a stable roll per ship.
        [HarmonyPatch(typeof(DungeonNode), nameof(DungeonNode.IsVisible), MethodType.Setter)]
        static class OrbitLines
        {
            static void Prefix(DungeonNode __instance, bool __0, ref float ___orbitRot, ref string ___orbitLineKey)
            {
                var info = __instance.Info;
                if (!__0 || Game == null || info?.Parent == null) return;
                var system = info.Parent;
                // Reset draws the host's new map before its first network update.
                int seed = Campaign.UniverseSeed;
                system.OrbitLineRotation = new Random(seed ^ system.InternalId).Next(360);
                // The orbit belongs to the berth, including when a returning
                // guest discovers that the derelict has changed hands.
                var random = new Random(seed ^ MapManifest.Origin(info));
                ___orbitRot = system.OrbitLineRotation + (float)random.NextDouble() * 20 - 10;
                ___orbitLineKey = "OrbitLines" + random.Next(1, 4);
            }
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
