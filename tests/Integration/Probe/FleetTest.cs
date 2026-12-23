using System;
using System.IO;
using CoopPlay;
using HarmonyLib;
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

    CrewView Panel => Host ? CrewView.System : index == 1 ? CrewView.Modifications :
        index == 2 ? CrewView.Ship : CrewView.Drones;

    void FleetTest()
    {
        Check(Session != null, "Session ended");
        switch (step)
        {
            case 4:
                if (!Together("starting", FleetKey())) return;
                Check(!Session.FollowHost, "Follow should be opt-in");
                if (Host)
                {
                    Ok(Cargo.Set(Supply.Scrap, 8));
                    var before = FleetOperations.State(GlobalSettings.GameState.ThePlayer);
                    var buy = new FleetEdit(FleetAction.Craft, 0, 0, nameof(CraftGeneratorMod));
                    Check(!FleetOperations.Apply(new[] { buy, buy }, before), "Accepted an unaffordable batch");
                    Check(Protocol.Matches(before, FleetOperations.State(GlobalSettings.GameState.ThePlayer)),
                        "Failed purchase left a partial change");
                }
                else CrewNavigation.Toggle(Panel);
                Next();
                break;
            case 5:
                if (!AllObserved("panels", Cargo.Get(Supply.Scrap) == 8)) return;
                Check(CrewNavigation.Current == Panel, "Wrong independent view");
                if (Host)
                {
                    int before = Cargo.Items.Length;
                    Mark("items", before.ToString());
                }
                else if (index == 1)
                {
                    var ui = ModificationUI.Instance;
                    ui.CraftingList.Refresh();
                    var rows = Traverse.Create(ui.CraftingList).Field("craftingItems").GetValue<UIUpgradeItem[]>();
                    var generator = Array.Find(rows, row => row.ModificationList.Exists(m => m is CraftGeneratorMod));
                    Check(generator != null, "Native generator recipe missing");
                    var queue = ui.QueueContainer.modList;
                    Check(queue.AddBackendItem("craft", new CraftGeneratorMod(), false, generator), "Native recipe queue");
                    Check(queue.Execute() && Session.Editing, "Guest execution bypassed host");
                }
                else Check(Session.RequestFleet(new FleetEdit(FleetAction.Craft, 0, 0, nameof(CraftGeneratorMod))),
                    "Purchase request");
                Next();
                break;
            case 6:
                if (Session.Editing || !Seen("items") || Cargo.Get(Supply.Scrap) != 0) return;
                Check(Cargo.Items.Length == int.Parse(ReadMarker("items")) + 1, "Duplicate purchase");
                Check(CrewNavigation.Current == Panel, "Edit moved another player");
                if (!Together("purchase", FleetKey())) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 7:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady) return;
                if (!Host)
                {
                    AccessTools.Method(typeof(GalaxyMapManager), "CancelButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                    BoardingConfigUi.Instance.IsVisible = false;
                    Check(Boarding.Preparing && BoardingConfigUi.Instance.IsVisible, "Guest dismissed boarding");
                }
                if (!Seen("boarding-panels", index))
                {
                    var panel = index % 2 == 0 ? CrewView.Ship : CrewView.Modifications;
                    CrewNavigation.Toggle(panel);
                    Check(CrewNavigation.Current == panel && Boarding.Preparing, "Boarding panel " + panel);
                    CrewNavigation.Toggle(panel);
                    Check(CrewNavigation.Current == CrewView.Boarding && BoardingConfigUi.Instance.IsVisible,
                        "Boarding panel did not return");
                    Mark("boarding-panels");
                }
                if (!Together("forced")) return;
                if (index == 1) AccessTools.Method(typeof(BoardingConfigUi), "SwapDroneSlots")
                    .Invoke(BoardingConfigUi.Instance, new object[] { 2, 4 });
                Next();
                break;
            case 8:
                if (Member(5) == null || !Together("arranged", FleetKey())) return;
                if (index == 1) Disconnect(Session);
                Next();
                break;
            case 9:
                if (Session.Reconnecting || Session.Count != count || !Session.AllReady ||
                    (index <= 1 && Session.Reconnects == 0)) return;
                Check(Boarding.Preparing && BoardingConfigUi.Instance.IsVisible, "Rejoin lost boarding");
                if (!Together("rejoin")) return;
                if (Host)
                {
                    Ok(Boarding.Assign(Member(5), 3));
                    AccessTools.Method(typeof(GalaxyMapManager), "CancelButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                    CrewNavigation.Dismiss();
                }
                Next();
                break;
            case 10:
                if (!Session.AllReady || Session.Stage != Stage.Map || Member(3) == null ||
                    CrewNavigation.Current != Panel || !Together("restored")) return;
                Check(!Session.FollowHost, "Lost follow preference");
                Log("Independent panels, concurrent crafting, forced loadout, rejoin and cancellation passed");
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 11:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady) return;
                if (!Host)
                {
                    Check(!Boarding.Assign(Member(1), 4).Succeeded, "Guest reassigned");
                    Check(!DroneAbilities.Grant(DroneUpgradeType.Scanner, out _).Succeeded, "Guest granted equipment");
                }
                if (!Together("prepare")) return;
                if (index == 1 && !Seen("rename", index))
                {
                    Check(Session.RequestFleet(new FleetEdit(FleetAction.Rename, 1, 0, "Voyager")), "Boarding rename");
                    Mark("rename");
                }
                if (!AllObserved("renamed", Member(1)?.DroneName == "Voyager")) return;
                if (Host) Refit();
                Next();
                break;
            case 12:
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
                    Check(Session.Finalizing && !Session.CanLaunch, "Launch did not wait for final acknowledgements");
                }
                Log("Matching ships, resources, cargo, reserve, repairs and loadouts");
                Next();
                break;
            case 13:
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
