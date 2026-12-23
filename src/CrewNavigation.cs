using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class CrewNavigation
    {
        static readonly string[] labels = { "System Map", "Galaxy Map", "Universe", "Modifications",
            "Ship Config", "Drone Config", "Boarding", "Travel" };
        bool forced, restore;
        CrewView prior;
        GalaxyMapState priorMap;
        DungeonInfo ship;
        StarSystemInfo system;

        internal static CrewView Current
        {
            get
            {
                if (Travel.IsMoving || Maps.Universe != null && Maps.Universe.IsInTravelMode) return CrewView.Travel;
                if (ModificationUI.Instance != null && ModificationUI.Instance.IsShowing) return CrewView.Modifications;
                if (BoardingConfigShipUpgradeUi.Instance != null && BoardingConfigShipUpgradeUi.Instance.IsVisible) return CrewView.Ship;
                if (Boarding.Preparing) return CrewView.Boarding;
                if (BoardingConfigUi.Instance != null && BoardingConfigUi.Instance.IsVisible) return CrewView.Drones;
                return Maps.View == GalaxyMapState.Universe ? CrewView.Universe :
                    Maps.View == GalaxyMapState.StarSystems ? CrewView.Galaxy : CrewView.System;
            }
        }

        internal static bool Switching { get; private set; }

        internal static void BoardingPanels(Session game)
        {
            if (!Boarding.Preparing || game.Stage != Stage.Boarding || BoardingConfigUi.Instance == null ||
                !game.AllReady || Dialogs.Visible || game.Finalizing) return;
            if (Input.GetKeyDown(KeyCode.F7)) Toggle(CrewView.Modifications);
            else if (Input.GetKeyDown(KeyCode.F8)) Toggle(CrewView.Ship);
            else if (Current == CrewView.Boarding && !BoardingConfigUi.Instance.IsVisible) RestoreBoarding();
        }

        static void RestoreBoarding()
        {
            if (!Boarding.Preparing || BoardingConfigUi.Instance == null || Current != CrewView.Boarding) return;
            BoardingConfigUi.Instance.SetLatestData(true);
            BoardingConfigUi.Instance.IsVisible = true;
        }

        internal static void Toggle(CrewView view)
        {
            string method = view == CrewView.Modifications ? "ModificationsButtonPressed" :
                view == CrewView.Ship ? "ShipUpgradesButtonPressed" : "UpgradesButtonPressed";
            bool boarding = Boarding.Preparing;
            if (boarding && Current != view && Current != CrewView.Boarding) return;
            Switching = true;
            try
            {
                if (boarding && Current == CrewView.Boarding) BoardingConfigUi.Instance.IsVisible = false;
                AccessTools.Method(typeof(GalaxyMapManager), method).Invoke(GalaxyMapManager.Instance, null);
                if (boarding) RestoreBoarding();
            }
            finally { Switching = false; }
        }

        static bool Panel(CrewView view) => view >= CrewView.Modifications && view <= CrewView.Drones;

        internal static void Dismiss()
        {
            if (DialogUI.Instance != null && DialogUI.Instance.IsShowing) DialogUI.Instance.CloseDialog();
            if (ObjectivesUI.Instance != null && ObjectivesUI.Instance.IsShowing) ObjectivesUI.Instance.Hide();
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
            if (editor != game.Slot)
            {
                game.FleetNotice = (game.Players[editor] ?? "A crew member") + " changed the fleet. Check your selection.";
                if (DialogUI.Instance != null && DialogUI.Instance.IsShowing) DialogUI.Instance.CloseDialog();
            }
            if (view == CrewView.Modifications)
            {
                var mods = ModificationUI.Instance;
                mods.QueueContainer.modList.Clear(false);
                mods.Refresh();
                mods.RefreshScrap();
                AccessTools.Method(typeof(ModificationUI), "ResetToInitialState").Invoke(mods, new object[] { true });
            }
            else if (view == CrewView.Ship) BoardingConfigShipUpgradeUi.Instance.SetLatestData();
            else BoardingConfigUi.Instance.SetLatestData(Boarding.Preparing);
        }

        internal void Override(bool board, bool travel)
        {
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
            if (travel || frame.Gate || game.Views[game.HostSlot] == CrewView.Travel || Maps.Universe.IsInTravelMode)
                return false;
            if (game.FollowHost)
            {
                restore = false;
                var target = game.Views[game.HostSlot];
                if (Panel(Current) && (Current != target || Maps.View != frame.View)) Dismiss();
                if (Panel(target) && Maps.View == frame.View && Current != target) Toggle(target);
                return Panel(Current);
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

        internal static void Display(Session game)
        {
            if (game == null || World.IsLoaded || Maps.View == GalaxyMapState.None ||
                (game.Stage != Stage.Map && game.Stage != Stage.Boarding)) return;
            string text = "CREW   " + game.Count + "/4";
            if (game.Stage == Stage.Boarding) text += game.Finalizing ?
                "\nConfirming final loadout..." : "\n[F7] Modifications    [F8] Ship";
            for (int i = 0; i < game.Players.Length; i++)
                if (game.Players[i] != null)
                    text += "\n" + game.Players[i] + (i == game.HostSlot ? " [HOST]" : "") + "   " + labels[(int)game.Views[i]];
            if (!game.Hosting && game.Stage == Stage.Map && game.Views[game.HostSlot] != CrewView.Travel)
                text += "\n[F] Follow Host   " + (game.FollowHost ? "ON" : "OFF");
            if (game.Hosting && game.StableMap) text += "\n[F6] Crew   " + (game.Open ? "OPEN" : "CLOSED");
            GUI.Box(new Rect(Screen.width - 294, 6, 288, 48 + game.Count * 17), text);
        }
    }
}
