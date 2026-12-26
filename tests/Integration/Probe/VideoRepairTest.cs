using System;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    bool videoNursery;
    float noiseStart;

    static Traverse CameraNoise(int number)
    {
        var list = Traverse.Create(HUDOnlyCameraController.Instance).Field("dronePropertyList")
            .GetValue<System.Collections.IEnumerable>();
        if (list != null)
            foreach (object item in list)
            {
                var camera = Traverse.Create(item);
                if (camera.Field("DroneNumber").GetValue<int>() == number &&
                    camera.Field("isStaticOnNoise").GetValue<bool>()) return camera;
            }
        return null;
    }

    bool CheckStatic()
    {
        if (!Seen("camera-view", index))
        {
            Focus(Host ? 1 : 2);
            Mark("camera-view");
        }
        if (!Together("camera-view")) return false;
        var hud = HUDOnlyCameraController.Instance;
        if (!Seen("camera-noise", index))
        {
            if (Host) hud.FireStaticOnDisabled(2);
            noiseStart = UnityEngine.Time.realtimeSinceStartup;
            Mark("camera-noise");
        }
        var effect = CameraNoise(2);
        if (!Seen("shared-noise", index))
        {
            Check(UnityEngine.Time.realtimeSinceStartup - noiseStart < 5, "Missing static on the second drone");
            if (effect == null) return false;
            Check(CameraNoise(1) == null && hud.StaticShader.enabled == !Host, "Static affected the wrong camera");
            Mark("shared-noise", effect.Field("staticNoiseStrengthFactor").GetValue<float>().ToString("R"));
        }
        if (!Together("shared-noise", ReadMarker("shared-noise", index)) || effect != null) return false;
        Check(!hud.StaticShader.enabled, "Static did not clear");
        return Together("camera-clear");
    }

    // Exercise the real failure and recovery callbacks without spending
    // an hour in a mission. Starter systems normally postpone both.
    static void SetVideoFailure(Drone drone, bool fail)
    {
        var system = GlobalSettings.GameState.ThePlayer.CurrentStarSystem;
        bool nursery = system.IsNursery;
        try
        {
            system.IsNursery = false;
            if (fail) drone.TimeOfNextVideoLoss = Math.Max(0.001f, drone.TimePassed);
            drone.TimeOfNextVideoRestore = drone.TimePassed + (fail ? 30 : 0);
            Traverse.Create(drone).Field("_videoFailManager").GetValue<VideoFailManager>().Update();
            Check(drone.VideoSignalLost == fail, "Failed to change video signal");
        }
        finally { system.IsNursery = nursery; }
    }

    static bool HasRepair(IDrone drone)
    {
        var repair = new RepairDroneVideoMod();
        repair.SetTarget(drone);
        return repair.CanApplyModToTarget();
    }

    void VideoRepair()
    {
        Check(Session != null, "Lost crew during video repair");
        if (Session.Restoring || Session.Synchronizing || Session.ApplyingSnapshot || !Session.AllReady) return;
        if (step < 12 && (Session.Stage != Stage.Mission || !World.IsLoaded ||
            !GlobalSettings.MissionStarted || GameSync.Rebuilding)) return;
        var drone = World.FindDrone(2)?.Native;
        var player = GlobalSettings.GameState.ThePlayer;
        var ship = player.MyShip;
        bool buyer = index == (simulateRelay ? 0 : 1);
        switch (step)
        {
            case 7:
                if (!CheckStatic() || !Together("signal-ready")) return;
                Focus(0);
                if (Host)
                {
                    SetVideoFailure(drone, true);
                    // DungeonManager records schematic damage on the frame
                    // the ship loses its signal, outside VideoFailManager.
                    videoNursery = player.CurrentStarSystem.IsNursery;
                    player.CurrentStarSystem.IsNursery = false;
                    ship.TimeOfNextVideoLoss = Math.Max(0.001f, ship.TimePassed);
                    ship.TimeOfNextVideoRestore = ship.TimePassed + 30;
                }
                Next();
                break;
            case 8:
                if (!AllObserved("video-failed", drone.VideoSignalLost && ship.VideoSignalLost)) return;
                Check(UniverseSaveFile.Get("DRONE_" + drone.InternalID, "HASFAILED", false), "Lost video failure history");
                Check(new RepairShipVisualMod().CanApplyModToTarget(), "Lost schematic failure history");
                if (Host)
                {
                    SetVideoFailure(drone, false);
                    ship.TimeOfNextVideoRestore = ship.TimePassed;
                }
                Next();
                break;
            case 9:
                if (drone.VideoSignalLost || ship.VideoSignalLost || !Together("video-restored")) return;
                if (Host) player.CurrentStarSystem.IsNursery = videoNursery;
                if (Host && simulateRelay) Ok(MissionControl.Pause());
                Next();
                break;
            case 10:
                if (simulateRelay)
                {
                    if (!MissionControl.IsPaused || !Together("paused")) return;
                    if (Host) Mark("change");
                }
                Next();
                break;
            case 11:
                if (simulateRelay && Session.Generation != 2) return;
                Check(new RepairShipVisualMod().CanApplyModToTarget(), "Lost schematic repair after handoff");
                if (MissionControl.IsPaused)
                {
                    if (Session.Hosting) Ok(MissionControl.Resume());
                    return;
                }
                if (!Together("video-exit")) return;
                if (Session.Hosting)
                {
                    var result = MissionControl.Extract();
                    if (!result.Succeeded) Ok(MissionControl.Extract());
                }
                Next();
                break;
            case 12:
                if (World.IsLoaded || Session.Stage != Stage.Map || Maps.SelectedShip == null || frames < 100) return;
                Check(HasRepair(Member(2)) && !HasRepair(Member(1)), "Incorrect video repair options");
                Check(new RepairShipVisualMod().CanApplyModToTarget(), "Schematic repair missing after extraction");
                if (!Together("eligible", FleetKey())) return;
                if (buyer)
                    Check(!Session.Hosting && Session.RequestFleet(new FleetEdit(FleetAction.Modify,
                        FleetOperations.Index(Member(2)), 0, nameof(RepairDroneVideoMod))), "Guest could not submit repair");
                Next();
                break;
            case 13:
                if (Session.Editing || Cargo.Get(Supply.Scrap) != 27) return;
                Check(!HasRepair(Member(2)), "Video repair still available after payment");
                if (!Together("repaired", FleetKey() + "/" + Member(2).TimeOfNextVideoLoss)) return;
                if (buyer)
                    Check(!Session.Hosting && Session.RequestFleet(new FleetEdit(FleetAction.Modify,
                        FleetOperations.Index(ship), 0, nameof(RepairShipVisualMod))), "Guest could not submit ship repair");
                Next();
                break;
            case 14:
                if (Session.Editing || Cargo.Get(Supply.Scrap) != 7) return;
                Check(!new RepairShipVisualMod().CanApplyModToTarget(), "Schematic repair still available after payment");
                if (!Together("ship-repaired", FleetKey() + "/" + ship.TimeOfNextVideoLoss + "/" +
                    ship.TimeOfNextWarningVideoLoss + "/" + ship.TimeOfNextVideoRestore)) return;
                Log("Guest repaired the drone camera for seven scrap and the schematic for twenty");
                Finish("PASS");
                break;
        }
    }
}
