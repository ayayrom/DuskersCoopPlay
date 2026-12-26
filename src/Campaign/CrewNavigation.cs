using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class CrewNavigation
    {
        internal static CrewView MissionView
        {
            get
            {
                if (MissionLog.Reading) return !GlobalSettings.MissionStarted && LogUI.Instance.Tag == 1 ?
                    CrewView.Briefing : CrewView.Log;
                if (!GlobalSettings.MissionStarted) return CrewView.Loading;
                if (AliasUI.Instance?.IsShowing == true) return CrewView.Aliases;
                if (DroneSwapUi2.Instance?.IsVisible == true) return CrewView.Swap;
                if (GameMenus.Current != null) return CrewView.Menu;
                return Views.Mode == CameraMode.Drone ? CrewView.Drone : CrewView.Schematic;
            }
        }
        bool forced, restore, followingPanel;
        CrewView prior;
        GalaxyMapState priorMap;
        DungeonInfo ship;
        StarSystemInfo system;

        internal static CrewView Current
        {
            get
            {
                if (Travel.IsMoving || Maps.Universe != null && Maps.Universe.IsInTravelMode) return CrewView.Travel;
                if (TradeUI.Instance != null && TradeUI.Instance.IsShowing) return CrewView.Trading;
                if (ModificationUI.Instance != null && ModificationUI.Instance.IsShowing) return CrewView.Modifications;
                if (BoardingConfigShipUpgradeUi.Instance != null && BoardingConfigShipUpgradeUi.Instance.IsVisible) return CrewView.Ship;
                if (Boarding.Preparing) return CrewView.Boarding;
                if (BoardingConfigUi.Instance != null && BoardingConfigUi.Instance.IsVisible) return CrewView.Drones;
                return Maps.View == GalaxyMapState.Universe ? CrewView.Universe :
                    Maps.View == GalaxyMapState.StarSystems ? CrewView.Galaxy : CrewView.System;
            }
        }

        internal static CrewView MapView
        {
            get
            {
                // On resume the host can reach the map while a guest still has
                // the previous scene's destroyed manual in Controls.Focus.
                if (Maps.View == GalaxyMapState.None) return CrewView.Loading;
                if (MissionLog.Reading) return CrewView.Log;
                var view = Current;
                if (view > CrewView.Universe) return view;
                return Controls.Focus == InputLayer.Map ? view : CrewView.Menu;
            }
        }

        // During a scene change Controls.Focus also runs from the API's own
        // update. The previous scene's manual canvas can already be destroyed.
        [HarmonyPatch(typeof(Manual), nameof(Manual.IsVisible), MethodType.Getter)]
        internal static class ManualVisibility
        {
            static bool Prefix(GameObject ___canvasContainerObject, ref bool __result)
            {
                if (NativePiloting.Game == null || ___canvasContainerObject != null) return true;
                __result = false;
                return false;
            }
        }

        internal static bool Switching { get; private set; }
        static BoardingConfigUi covered;

        // The loadout was only hidden by F7/F8. Reopen it through the native
        // map so its visibility flags agree, but keep the current drone and slot.
        [HarmonyPatch(typeof(BoardingConfigUi), "SetLatestData", typeof(bool))]
        internal static class ReturnToLoadout
        {
            internal static bool Returning;
            static bool Prefix(BoardingConfigUi __instance, int ____currentDroneSlot, bool ____needsInitialData)
            {
                if (!Returning || ____currentDroneSlot < 0 || ____needsInitialData) return true;
                FleetFocus.RefreshDrones(__instance);
                return false;
            }
        }

        // The map treats an invisible loadout as Escape. F7/F8 temporarily cover
        // it with a different window, which can stay open for many frames.
        [HarmonyPatch(typeof(GalaxyMapManager), "DoUpdate")]
        internal static class BoardingWindow
        {
            // Don't let the map consume the same Escape and open its pause menu.
            static bool Open(BoardingConfigUi ui) => ui.IsVisible || NativePiloting.Game != null &&
                Boarding.Preparing && (ui == covered || Input.GetKeyDown(KeyCode.Escape));

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions,
                    AccessTools.PropertyGetter(typeof(BoardingConfigUi), nameof(BoardingConfigUi.IsVisible)),
                    AccessTools.Method(typeof(BoardingWindow), nameof(Open)));

            // Let the map retire a closed ship window before restoring the
            // loadout. The same Escape must not also close the loadout.
            static void Postfix()
            {
                if (covered != null && NativePiloting.Game != null && !Input.GetKeyDown(KeyCode.Escape))
                    RestoreBoarding();
            }
        }

        internal static void BoardingPanels(Session game)
        {
            if (!Boarding.Preparing)
            {
                covered = null;
                return;
            }
            var ui = BoardingConfigUi.Instance;
            if (ui == null || !ui.IsVisible && covered != ui) return;
            // Native Escape also enables the map when a guest's close was vetoed.
            if (SystemOverlayUI.Instance.IsVisible) SystemOverlayUI.Instance.IsVisible = false;
            if (game.Stage != Stage.Boarding || !game.AllReady || Dialogs.Visible || game.Finalizing) return;
            if (Input.GetKeyDown(KeyCode.F7)) Toggle(CrewView.Modifications);
            else if (Input.GetKeyDown(KeyCode.F8)) Toggle(CrewView.Ship);
        }

        static void RestoreBoarding()
        {
            if (covered == null || covered != BoardingConfigUi.Instance || !Boarding.Preparing || Current != CrewView.Boarding) return;
            covered = null;
            ReturnToLoadout.Returning = true;
            try
            {
                AccessTools.Method(typeof(GalaxyMapManager), "ShowDroneBoardingConfigWindow", new[] { typeof(bool), typeof(bool) })
                    .Invoke(GalaxyMapManager.Instance, new object[] { true, true });
            }
            finally { ReturnToLoadout.Returning = false; }
        }

        internal static void Toggle(CrewView view)
        {
            if (view == CrewView.Trading)
            {
                // The map's own ShowTradingPost rolls stock and increments
                // the visit counters. Followers only open the populated UI.
                var post = Trading.Current;
                if (post == null || Maps.SelectedShip != post || !post.HaveVisited || Boarding.Preparing) return;
                TradeUI.Instance.Show();
                SystemOverlayUI.Instance.IsVisible = false;
                Mothership.Instance.HideShip();
                return;
            }
            string method = view == CrewView.Modifications ? "ModificationsButtonPressed" :
                view == CrewView.Ship ? "ShipUpgradesButtonPressed" : "UpgradesButtonPressed";
            bool boarding = Boarding.Preparing;
            if (boarding && Current != view && Current != CrewView.Boarding) return;
            Switching = true;
            try
            {
                if (boarding && Current == CrewView.Boarding)
                {
                    covered = BoardingConfigUi.Instance;
                    covered.IsVisible = false;
                }
                AccessTools.Method(typeof(GalaxyMapManager), method).Invoke(GalaxyMapManager.Instance, null);
                if (boarding) RestoreBoarding();
            }
            finally { Switching = false; }
        }

        static bool Panel(CrewView view) => view == CrewView.Trading ||
            view >= CrewView.Modifications && view <= CrewView.Drones;

        static readonly AccessTools.FieldRef<DialogUI, bool> closing =
            AccessTools.FieldRefAccess<DialogUI, bool>("hasResult");

        internal static void Dismiss()
        {
            // CloseDialog starts a 50 ms timer. Restarting it on every map
            // snapshot can keep an advisory open indefinitely during boarding.
            if (Dialogs.Visible && !closing(DialogUI.Instance)) DialogUI.Instance.CloseDialog();
            if (Manual.IsVisible) Manual.IsVisible = false;
            if (ObjectivesUI.Instance != null && ObjectivesUI.Instance.IsShowing) ObjectivesUI.Instance.Hide();
            if (TradeUI.Instance != null && TradeUI.Instance.IsShowing)
                GalaxyMapManager.Instance.CloseTradingPostButtonPressed();
            if (ModificationUI.Instance != null && ModificationUI.Instance.IsShowing)
            {
                ModificationUI.Instance.QueueContainer.modList.Clear(false);
                Toggle(CrewView.Modifications);
            }
            if (BoardingConfigShipUpgradeUi.Instance != null && BoardingConfigShipUpgradeUi.Instance.IsVisible)
                Toggle(CrewView.Ship);
            if (!Boarding.Preparing && BoardingConfigUi.Instance != null && BoardingConfigUi.Instance.IsVisible)
                AccessTools.Method(typeof(GalaxyMapManager), "ShowDroneBoardingConfigWindow", new[] { typeof(bool) })
                    .Invoke(GalaxyMapManager.Instance, new object[] { false });
        }

        internal static void Refresh(Session game, int editor)
        {
            var view = Current;
            if (!Panel(view) && view != CrewView.Boarding) return;
            if (view == CrewView.Trading) FleetFocus.RefreshTrade();
            else if (view == CrewView.Modifications) FleetFocus.RefreshMods(ModificationUI.Instance, editor == game.Slot);
            else if (view == CrewView.Ship) FleetFocus.RefreshShip(BoardingConfigShipUpgradeUi.Instance);
            else FleetFocus.RefreshDrones(BoardingConfigUi.Instance);
        }

        internal void Override(bool board, bool travel)
        {
            if (board || travel) followingPanel = false;
            if (board && !forced && !Boarding.Preparing)
            {
                prior = Current;
                priorMap = Maps.View;
                ship = Maps.SelectedShip;
                system = Maps.SelectedSystem;
                forced = true;
                restore = false;
            }
            if ((board || travel) && !Boarding.Preparing) Dismiss();
            if (travel) restore = false;
            if (!board && forced && !Boarding.Preparing)
            {
                restore = !travel;
                forced = false;
            }
        }

        internal void Cancel()
        {
            Dismiss();
            AccessTools.Method(typeof(GalaxyMapManager), "CancelButtonPressed").Invoke(GalaxyMapManager.Instance, null);
            Dismiss();
            restore = forced;
            forced = false;
        }

        internal bool Independent(Session game, WorldFrame frame, bool travel)
        {
            bool wasFollowingPanel = followingPanel;
            followingPanel = false;
            if (travel || frame.Gate || game.Views[game.HostSlot] == CrewView.Travel || Maps.Universe.IsInTravelMode)
                return false;
            if (game.FollowHost)
            {
                restore = false;
                var target = game.Views[game.HostSlot];
                // Native Escape can close a followed window without going through
                // a navigation button. Don't immediately open it again.
                if (wasFollowingPanel && Current <= CrewView.Universe)
                {
                    game.FollowHost = false;
                    return true;
                }
                if (Panel(Current) && (Current != target || Maps.View != frame.View)) Dismiss();
                if (Panel(target) && Maps.View == frame.View && Current != target) Toggle(target);
                followingPanel = Panel(Current);
                return followingPanel;
            }
            if (restore)
            {
                if (Maps.View != priorMap)
                {
                    if (priorMap == GalaxyMapState.Dungeons && ship?.Parent != null && ship.Parent != Maps.CurrentSystem)
                    {
                        if (Maps.View != GalaxyMapState.StarSystems) Maps.SwitchTo(GalaxyMapState.StarSystems);
                        else Maps.Preview(ship.Parent);
                    }
                    else Maps.SwitchTo(priorMap);
                    return true;
                }
                if (priorMap == GalaxyMapState.StarSystems && system != null) Maps.Select(system);
                if (priorMap == GalaxyMapState.Dungeons && ship != null) Maps.Select(ship);
                if (Panel(prior) && Current != prior) Toggle(prior);
                restore = false;
            }
            return true;
        }

        // The campaign stays in Stage.Map while individual players use other windows.
        internal static bool OnMap(Session game) => game.Stage == Stage.Map && !World.IsLoaded &&
            Maps.View != GalaxyMapState.None && SystemOverlayUI.Instance != null && SystemOverlayUI.Instance.IsVisible &&
            !GalaxyMapManager.ShowingUI && Controls.Focus == InputLayer.Map && Current <= CrewView.Universe;
    }
}
