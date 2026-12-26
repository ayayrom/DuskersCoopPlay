using System;
using System.Linq;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    // A guest rebuilds the original bay first. Transferring during arrival at
    // a perpendicular airlock exercises both layouts in the same frame.
    void TransferRedock()
    {
        if (Session == null || Session.Count != count || !Session.AllReady || Session.Restoring ||
            !World.IsLoaded || !GlobalSettings.MissionStarted || Session.Synchronizing) return;
        var ship = BoardingShip.Instance;
        switch (step)
        {
            case 7:
                if (MissionControl.IsPaused || !Together("start-bay")) return;
                if (Host)
                {
                    ClearGeneratedEnemies();
                    var pilot = World.FindDrone(2);
                    Fit(2, DroneUpgradeType.Sensor);
                    pilot.Native.Drop(DropItemType.Sensor, (IDropperUpgrade)pilot.Upgrade(DroneUpgradeType.Sensor),
                        pilot.Position, pilot.Native.CurrentRoom);
                    Mark("hardware", PlaceHardware(World.FindDrone(1).Native).ThisUpgrade.Id.ToString());
                    Ok(Enemies.Spawn(EnemyKind.Brute, World.BoardingRoom, out _));
                    Mark("origin", World.DockedAirlock.Label);
                    bool horizontal = ship.CurrentAirlock.transform.rotation.w == 1;
                    var port = World.Doors.Where(d => d.IsAirlock && !d.IsDocked)
                        .OrderBy(d => (d.Corridor.transform.rotation.w == 1) == horizontal).First();
                    Mark("berth", port.Label);
                    ship.Dock(port.Corridor);
                }
                Next();
                break;
            case 8:
                if (!ship.IsRedockingShip || ship.ShipAlpha < 0.3f ||
                    !(bool)AccessTools.Field(typeof(BoardingShip), "isFadingInShip").GetValue(ship)) return;
                if (Host && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                if (!MissionControl.IsPaused || !Together("arriving", BayState(true))) return;
                if (Host) Mark("change");
                Next();
                break;
            case 9:
                if (Session.Generation != 2 || !MissionControl.IsPaused) return;
                Check(Session.Hosting == (index == 1), "Wrong owner after redock transfer");
                Check(ship.IsRedockingShip && BayState(true) == ReadMarker("arriving"),
                    "Docking progress or passengers changed during host transfer");
                if (!Together("restored-bay")) return;
                if (Session.Hosting) Ok(MissionControl.Resume());
                Next();
                break;
            case 10:
                if (!Seen("docked", index))
                {
                    if (ship.IsRedockingShip || World.DockedAirlock == null) return;
                    if (Session.Hosting && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                    if (!MissionControl.IsPaused) return;
                    Mark("docked", BayState(false));
                }
                if (!Together("docked", ReadMarker("docked", index))) return;
                if (Session.Hosting)
                {
                    var origin = World.Doors.Single(d => d.Label == ReadMarker("origin"));
                    Ok(MissionControl.Resume());
                    ship.Dock(origin.Corridor);
                }
                Next();
                break;
            case 11:
                if (ship.IsRedockingShip || World.DockedAirlock?.Label != ReadMarker("origin")) return;
                if (Session.Hosting && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                if (MissionControl.IsPaused && Together("returned", BayState(false, "origin"))) Finish("PASS");
                break;
        }
    }

    string BayState(bool moving, string berth = "berth")
    {
        var ship = BoardingShip.Instance;
        Check(World.DockedAirlock?.Label == ReadMarker(berth), "Wrong redocking airlock");
        var bay = World.BoardingRoom.Bounds;
        string key = ship.CurrentAirlock.isPowered + "/" + ship.CurrentAirlock.door.powered + "/" +
            ship.ShipAlpha.ToString("F3") + "/" +
            ((float)AccessTools.Field(typeof(BoardingShip), "timerFade").GetValue(ship)).ToString("F3");
        foreach (string field in new[] { "isDockingChanging90Deg", "isDockingOnOppositeX", "isDockingOnOppositeY" })
            key += "/" + AccessTools.Field(typeof(BoardingShip), field).GetValue(ship);
        for (int i = 1; i <= 3; i++)
        {
            var drone = World.FindDrone(i);
            Check(bay.Contains((Vector2)drone.Position), "Lost drone " + i + " during redock");
            key += "/" + drone.Position.ToString("F2");
        }
        var sensor = Deployables.All.Single();
        var enemy = Enemies.All.Single();
        int id = int.Parse(ReadMarker("hardware"));
        var module = DungeonManager.Instance.ShipUpgrades.Single(m => m != null && m.ThisUpgrade?.Id == id);
        Check(sensor.Native.IsConnectedToBoardingShip == moving && enemy.Native.TravelingInShip == moving &&
            module.IsConnectedToBoardingShip == moving && bay.Contains((Vector2)sensor.Position) &&
            bay.Contains((Vector2)enemy.Position) && bay.Contains((Vector2)module.transform.position),
            "Lost sensor, enemy or hardware during redock");
        return key + "/" + sensor.Position.ToString("F2") + "/" + enemy.Position.ToString("F2") +
            "/" + module.transform.position.ToString("F2");
    }
}
