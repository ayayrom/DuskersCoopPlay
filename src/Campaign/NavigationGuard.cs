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

        internal static void Install(ModContext mod)
        {
            NativeActions.EditingFleet.Subscribe(mod, FleetMenus.Before);
            NativeActions.Navigating.Subscribe(mod, request =>
            {
                if (!request.IsCancelled && !Allow(request)) request.Cancel("Waiting for host approval.");
            });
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
