using System;
using System.IO;
using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    static string FleetKey()
    {
        var player = GlobalSettings.GameState.ThePlayer;
        return player.DaysAlive + "/" + player.Inventory.Scrap + "/" + player.Inventory.TotalPropulsionFuel + "/" +
            player.Inventory.JumpFuel + "/" + Convert.ToBase64String(FleetFrame.Capture(player));
    }

    static IDrone Member(int n) => Array.Find(Fleet.Members, d => d.DroneNumber == n);

    void Refit()
    {
        Ok(Cargo.Set(Supply.Scrap, 31));
        Ok(ShipSystems.Grant(ShipUpgradeType.RemotePower, true));
        Ok(DroneAbilities.Grant(DroneUpgradeType.Sensor, out var sensor));
        Ok(DroneAbilities.Grant(DroneUpgradeType.Scanner, out var spare));
        ((IStorageUpgrade)sensor).OverrideQuantity(2);
        sensor.NumMissions = 3;
        sensor.BreakProbability = 0.125f;
        Ok(Cargo.Equip(Member(2), 1, sensor));
        Member(2).DroneName = "Pioneer";
        Member(2).OverrideCurrentHitpoints(45);
        Member(2).CanBeFullyRepaired = true;
        Ok(Boarding.Assign(Member(2), 1));
        Ok(Boarding.Assign(Member(3), 5));
    }

    void FleetTest()
    {
        Check(Session != null, "Session ended");
        switch (step)
        {
            case 4:
                if (!Together("starting", FleetKey())) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 5:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady) return;
                if (!Host)
                {
                    Check(!Boarding.Assign(Member(1), 4).Succeeded, "Guest reassigned");
                    Check(!DroneAbilities.Grant(DroneUpgradeType.Scanner, out _).Succeeded, "Guest granted equipment");
                }
                if (!Together("prepare")) return;
                if (Host) Refit();
                Next();
                break;
            case 6:
                if (Member(1)?.DroneName != "Pioneer" || Member(5) == null || Cargo.Get(Supply.Scrap) != 31) return;
                var sensor = Member(1).Upgrades[1];
                Check(Member(1).CurrentHitPoints == 45 && sensor.NumMissions == 3 &&
                    ((IStorageUpgrade)sensor).Quantity == 2 && sensor.BreakProbability == 0.125f, "Refit");
                Check(ShipSystems.Get(ShipUpgradeType.RemotePower) != null && Cargo.Items.Length > 0, "Ship cargo");
                if (!Together("refit", FleetKey())) return;
                if (Host)
                {
                    Member(1).OverrideCurrentHitpoints(Member(1).TotalHitpoints);
                    Ok(Boarding.Ready(true));
                }
                Log("Matching ships, resources, cargo, reserve, repairs and loadouts");
                Next();
                break;
            case 7:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || frames < 100) return;
                var first = World.FindDrone(1);
                Check(World.Drones.Length == 2 && first.Name == "Pioneer" && first.MaxHealth == first.Health, "Deployment");
                Check(first.Upgrade(DroneUpgradeType.Sensor) != null && World.FindDrone(3) == null, "Boarded loadout");
                if (Together("deployed", first.PersistentId + "/" + first.Health + "/" + World.FindDrone(2).PersistentId))
                    Finish("PASS");
                break;
        }
    }
}
