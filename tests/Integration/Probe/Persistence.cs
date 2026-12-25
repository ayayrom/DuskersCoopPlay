using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    void PrepareUpgradeHistory()
    {
        // Only the host's completed run should contribute. A local guest copy
        // and solo history must not skip the guaranteed Stealth start.
        GlobalSettings.StealthUsedOnce = true;
        string guest = Directory.CreateDirectory(Path.Combine(CampaignSlot.Root, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(guest, "gamesave.txt"), "STEALTH_USED=True\nDiscoveredUpgrades=Sonic\n");
        if (!Host) return;
        string prior = Directory.CreateDirectory(Path.Combine(CampaignSlot.Root, Guid.NewGuid().ToString("N"))).FullName;
        CampaignSlot.Record(prior, 7351);
        CampaignSlot.Finish(prior);
        File.WriteAllText(Path.Combine(prior, "gamesave.txt"),
            "AREASENSOR_USED=True\nINTERFACE_USED=True\nDiscoveredUpgrades=Interface,Pry,Pry,Unknown\n" +
            "DiscoveredUpgradesExploring=AreaSensor,StealthField,Lure\nMISSIONS=50\n");
    }

    string SaveKey()
    {
        var player = GlobalSettings.GameState.ThePlayer;
        var ship = player.MyShip.Definition;
        Check(ship.Key != null && ship.Value != null &&
            ship.Key.name == UniverseSaveFile.Get("PLAYER", "DEFINITION", "") &&
            ship.Value.name == UniverseSaveFile.Get("PLAYER", "CLASS", ""), "Wrong saved ship model");
        string state = Session.Seed + "/" + Maps.Galaxy.InternalID + "/" + Maps.CurrentSystem.InternalId + "/" +
            player.CurrentDockedDungeon.InternalId + "/" + player.MyShip.Name + "/" + Balances();
        foreach (var d in Fleet.Members.OrderBy(member => member.DroneNumber))
        {
            state += " #" + d.InternalID + "/" + d.DroneNumber + "/" + d.DroneName + "/" + d.CurrentHitPoints;
            foreach (var item in d.Upgrades)
                if (item != null) state += "/" + item.Id + "=" + item.Definition.Type + "." +
                    (item as IStorageUpgrade)?.Quantity + "." + item.NumMissions + "." + item.BrokenState;
        }
        foreach (var item in ShipSystems.Installed) state += " +" + item.Id + "=" + item.UpgradeType;
        foreach (var item in Cargo.Items) state += " " + item.Name;
        return state;
    }

    void Persistence()
    {
        Check(Session != null, "Disconnected");
        if (!Session.AllReady || Travel.IsMoving || Maps.SelectedShip == null) return;
        if (scenario == "resume")
        {
            if (Member(1)?.DroneName != "Pioneer") return;
            string expected = File.ReadAllText(Path.Combine(Path.Combine(Path.GetDirectoryName(sync), "save"), "state-0"));
            string actual = SaveKey();
            Check(actual == expected, "Resume differs from save " + actual + " expected " + expected);
            Check(CampaignSlot.List().Length == (Host ? 1 : 0), "Guest save advertised");
            Check(File.Exists(GameFileHelper.AliasFullPath()), "Missing alias file after resume");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COOP_TEST_SAVE_BUILD")))
                Check(CommandHelper.GetAliasCommands().Exists(a => a.CommandName == "savedcheck") == Host,
                    "Resumed aliases did not match the local campaign");
            if (!Together("resumed", actual)) return;
            Log("Resumed " + actual);
            Finish("PASS");
            return;
        }
        switch (step)
        {
            case 4:
                if (!Seen("loaded", index))
                {
                    Check(GlobalSettings.AreaSensorUsedOnce && GlobalSettings.InterfaceUsedOnce &&
                        !GlobalSettings.StealthUsedOnce && GameSaveFile.Get("MISSIONS", 0) == 0,
                        "Unexpected first-use history or inherited missions");
                    Check(Member(1).Upgrades[0].Definition.Type == DroneUpgradeType.StealthField &&
                        Campaign.Knows(DroneUpgradeType.Lure) && !Campaign.Knows(DroneUpgradeType.Sonic) &&
                        GlobalSettings.DiscoveredUpgrades.Count(t => t == DroneUpgradeType.Pry) == 1,
                        "Starting fleet or upgrade discoveries did not follow hosted progress");
                    Mark("loaded", SaveKey());
                }
                string opening = ReadMarker("loaded", index);
                if (!Together("loaded", opening)) return;
                Log("Starting fleet " + opening);
                if (Host)
                {
                    GameSaveFile.Save("HNT_DISABLE", true);
                    GameSaveFile.Save("MSG_DJ", true);
                    Ok(Cargo.Set(Supply.Reserve, 30));
                    Refit();
                    GlobalSettings.GameState.ThePlayer.MyShip.Name = "Courier";
                }
                Next();
                break;
            case 5:
                if (Member(1)?.DroneName != "Pioneer" || Cargo.Get(Supply.Reserve) != 30 || !Together("ready")) return;
                if (index == 1)
                {
                    var repair = new FleetEdit(FleetAction.Modify, FleetOperations.Index(Member(1)), 0, nameof(RepairHpMod));
                    Check(Session.RequestFleet(repair, new FleetEdit(FleetAction.Craft, 0, 0, nameof(CraftGeneratorMod))),
                        "Could not request refit");
                }
                Next();
                break;
            case 6:
                // Wait for everyone to verify the repair before the scanner edit can
                // change the fleet underneath a slower observer.
                if (!Seen("repair-confirmed", index) && (Session.Editing || Member(1).CurrentHitPoints <= 45 ||
                    Cargo.Get(Supply.Scrap) != 22 || !Together("guest-repair", FleetKey()))) return;
                if (!Together("repair-confirmed")) return;
                if (index == 1)
                {
                    var scanner = Cargo.Items.OfType<ScannerUpgrade>().First();
                    Check(Session.RequestFleet(new FleetEdit(FleetAction.Equip, FleetOperations.Index(scanner), 2)),
                        "Could not equip scanner");
                }
                Next();
                break;
            case 7:
                if (!Member(2).Upgrades.Any(item => item is ScannerUpgrade) || !Together("guest-equipped", FleetKey())) return;
                if (Host)
                {
                    var ship = Travel.Routes(false, true).OrderBy(x => x.Days).First().Destination;
                    Ok(Maps.Select(ship));
                    Ok(Travel.Visit(ship));
                }
                Next();
                break;
            case 8:
                if (Campaign.DaysAlive <= 0 || Time.realtimeSinceStartup - started < 1) return;
                if (!Together("state", SaveKey())) return;
                if (Host) File.AppendAllText(GameFileHelper.AliasFullPath(), "\nsavedcheck=status\n");
                Log("Saved " + SaveKey());
                Finish("PASS");
                break;
        }
    }
}
