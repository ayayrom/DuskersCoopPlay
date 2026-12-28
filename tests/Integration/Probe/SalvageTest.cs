using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    bool Collecting => scenario.StartsWith("collector", StringComparison.Ordinal);
    bool Breach => scenario == "collector-breach";
    DoorHandle vent;
    bool heardCollector, retiredVacuum;
    float stowedAt = -1;
    bool TakingOver => scenario.StartsWith("takeover", StringComparison.Ordinal);
    bool LegacyTakeover => scenario.StartsWith("takeover-legacy", StringComparison.Ordinal);
    bool ProceduralTakeover => scenario == "takeover" || scenario == "takeover-resume";
    bool ScriptedTakeover => LegacyTakeover || scenario.StartsWith("takeover-opening", StringComparison.Ordinal);
    bool MissTakeover => scenario == "takeover-late" || ScriptedTakeover && simulateRelay;
    bool CancelTakeover => scenario == "takeover-cancel";
    bool CheckCapacity => CancelTakeover || scenario == "takeover-full";
    bool TransferExit => simulateRelay && !MissTakeover && !CancelTakeover;
    int approvals, transfers;
    float warningSince = -1;
    bool ReopenHull => (Collecting || TakingOver) &&
        scenario.EndsWith("-resume", StringComparison.Ordinal);

    // Create old saves for the two compatibility scenarios. The normal
    // Nursery test always starts through the unmodified lobby.
    [HarmonyPatch(typeof(CoopPlay.Session), nameof(CoopPlay.Session.Start))]
    static class PreviousOpening
    {
        internal static OpeningMode Mode;
        static void Prefix(ref OpeningMode __1) => __1 = Mode;
    }

    bool CheckOpening(string marker = "opening-backups")
    {
        var system = Maps.CurrentSystem;
        var ships = system.Dungeons;
        var records = UniverseSaveFile.GetAllGroups("OBJN_", "P", "SYS_NURSERY");
        Check(Session.ScriptedOpening && system.IsNursery && ships.Count == records.Count &&
            ships.Count == DungeonConfigurationManager.GetEarlyPlayDifficultyValues().Length,
            "Missing opening ships");
        var seen = new HashSet<int>();
        foreach (var ship in ships)
        {
            string key = "OBJN_" + ship.InternalId;
            int order = GalaxySaveFile.Get(ship.GroupKey, "EPIDX", -1);
            Check(order >= 0 && order < ships.Count && seen.Add(order) && records.Contains(key) &&
                UniverseSaveFile.Get(key, "EPIDX", -1) == order &&
                UniverseSaveFile.Get(key, "VISITED", false) == ship.HaveVisited, "Stale opening ship " + ship.Name);
        }
        Check(system.VisitedCount == ships.Count(s => s.HaveVisited), "Stale opening visit count");
        var originals = UniverseSaveFile.GetAllGroups("COPY_OBJN_", "P", "SYS_NURSERY");
        Check(originals.Count == records.Count, "Lost scripted reset roster");
        string saved = string.Join("|", records.Concat(originals).OrderBy(k => k).Select(k => k + "/" +
            string.Join(",", UniverseSaveFile.GetGroupDataItems(k).OrderBy(f => f.Key)
                .Select(f => f.Key + "=" + f.Value).ToArray())).ToArray());
        return Together(marker, UniverseSaveFile.Get("SYS_NURSERY", "SEED", 0) + "/" + saved);
    }

    // Matching players after a host change can still mean that both
    // inherited a new roll. Compare with the original derelict too.
    static string DockedGearKey()
    {
        var ship = GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon;
        var items = ship.InstalledInventory.Items.OfType<BaseShipUpgrade>().OrderBy(i => i.Id);
        return ship.InternalId + "/" + ship.ShipUpgradeSlots + "/" + string.Join(",", items.Select(item =>
        {
            var slot = ship.GetSlotByUpgrade(item);
            if (slot != null)
                Check(slot.InstalledUpgrade == item && slot.InstalledUpgradeGroupKey == item.GroupKey,
                    "Derelict mount refers to another item");
            if (World.IsLoaded)
            {
                var hardware = DungeonManager.Instance.ShipUpgrades.Find(m => m != null && m.ThisUpgrade?.Id == item.Id);
                Check(hardware == null || hardware.ThisUpgrade == item, "Room and installed upgrade disagree");
            }
            Check(UniverseSaveFile.Get(item.GroupKey, "P", "") == ship.GroupKey &&
                UniverseSaveFile.Get(item.GroupKey, "TYPE", "") == item.UpgradeType.ToString(),
                "Derelict upgrade saved under the wrong owner or type");
            return item.Id + "/" + item.UpgradeType + "/" + slot?.InternalId + "/" + slot?.SlotNumber;
        }).ToArray());
    }

    static string HullKey()
    {
        var player = GlobalSettings.GameState.ThePlayer;
        var hulls = new[] { player.MyShip, player.CurrentDockedDungeon };
        return string.Join("|", hulls.Select(ship => ship.InternalId + "/" + ship.DisplayName + "/" +
            ship.Name + "/" + ship.SceneName + "/" + ship.ScrapMax + "/" + ship.PFuelMax + "/" +
            ship.ShipUpgradeSlots + "/" + ship.FixedShipUpgradeType + "/" + ship.WasPlayerOwned + "/" +
            ship.Age + "/" + ship.IsDesignedShip + "/" + ship.EarlyPlayProperties?.DesignedShipFile + "/" +
            ship.designedShipTileData?.Length + "/" + ship.designedBoardObjects?.Count + "/" +
            ship.metaDataList?.Count + "/" + GenerationKey(ship)).ToArray());
    }

    static string GenerationKey(DungeonInfo ship)
    {
        int Setting(string key) => ship.Parent == null ? UniverseSaveFile.Get(ship.GroupKey, key, -1) :
            GalaxySaveFile.Get(ship.GroupKey, key, -1);
        string saved = string.Join("/", new[] { "SEED_C", "SEED_D", "EPIDX", "AI", "SP", "OBJPAN", "px30", "PD1" }
            .Select(key => Setting(key).ToString()).ToArray());
        if (ship.Parent == null) saved += "/" + UniverseSaveFile.Get(ship.GroupKey, "ITYPE", "");
        saved += "/" + (ship.InfestationType == null ? "absent" :
            string.Join(",", ship.InfestationType.Select(x => x.ToString()).ToArray()));
        var d = ship.CalculatedDifficultyValues;
        if (d == null) return saved;
        return saved + "/" + string.Join("/", new[] { d.InfestationTypeValue, d.EnemyRatioValue, d.HullIntegrityValue,
            d.TransporterValue, d.AsteroidValue, d.EventDoorValue, d.EventCloseValue, d.EventSwarmChewValue, d.VentValue }
            .Select(n => n.ToString("R")).ToArray());
    }

    static string ManifestKey(ShipManifest ship)
    {
        string state = ship.ShipId + "/" + ship.Name;
        for (int i = 0; i <= (int)Supply.Rations; i++) state += "/" + ship.Stock((Supply)i);
        return state + "/" + string.Join(",", Array.ConvertAll(ship.DroneIds, id => id.ToString())) +
            "/" + string.Join(",", ship.CargoKeys) + "/" + string.Join(",", ship.InstalledKeys);
    }

    void TrackApprovals()
    {
        Equipment.Items.Register(probeMod, "bridge", new ItemSpec("Bridge", ItemKind.ShipUpgrade));
        Takeover.Confirming.Subscribe(probeMod, request =>
            Mark("approval-" + ++approvals, ManifestKey(request.Current)));
        Takeover.Transferred.Subscribe(probeMod, _ => transfers++);
    }

    bool PrepareBridge()
    {
        var bag = Equipment.Current;
        string id = probeMod.ContentIdFor("bridge");
        var item = bag.First(id);
        if (Host && item == null)
        {
            Ok(bag.Grant(id));
            item = bag.First(id);
            Ok(bag.Install(item, GlobalSettings.GameState.ThePlayer.MyShip.InternalId, 0));
        }
        return item != null && item.IsInstalled && Together("bridge", item.Key);
    }

    void CheckBridge(string key)
    {
        var item = Equipment.Current.First(probeMod.ContentIdFor("bridge"));
        var ship = GlobalSettings.GameState.ThePlayer.MyShip;
        bool mounted = ship.ShipUpgradeSlots > 0;
        Check(item != null && item.Key == key && item.HostId == (mounted ? ship.InternalId : 0) &&
            item.Slot == (mounted ? 0 : -1), "Modded upgrade lost or attached to the wrong hull");
    }

    // Force the recovery roll only. The room still performs the ejection,
    // collection, deferred removal and reporting through the normal game.
    [HarmonyPatch(typeof(CollectorPermUpgrade), "CanCollect")]
    static class GuaranteedRecovery
    {
        static bool Prefix(ref bool __result) { __result = true; return false; }
    }

    [HarmonyPatch(typeof(Room), "VaporizePlayerDrones")]
    static class RetiringRoom
    {
        static void Prefix()
        {
            var probe = SimulatedLobby.current;
            if ((bool)AccessTools.Field(typeof(CoopPlay.Plugin), "reloading").GetValue(probe.plugin))
                probe.retiredVacuum = true;
        }
    }

    static readonly DroneUpgradeType[] tools = {
        DroneUpgradeType.Probe, DroneUpgradeType.Lure, DroneUpgradeType.Stun,
        DroneUpgradeType.Trap, DroneUpgradeType.ProximityMine
    };

    static string DroneRoster() => string.Join("|", Fleet.Members.OrderBy(d => d.DroneNumber)
        .Select(d => d.InternalID + "/" + WreckIdentity(d)).ToArray());

    static bool RecoveredSupplies(IEnumerable<IDrone> drones)
    {
        var gear = drones.Where(d => d.DroneNumber == 2 || d.DroneNumber == 3)
            .SelectMany(d => d.Upgrades).Where(g => g != null).ToArray();
        return tools.All(type => gear.Count(g => g.Definition.Type == type && ((IStorageUpgrade)g).Quantity == 1) == 1);
    }

    void PrepareCargo()
    {
        new Harmony("test.coopplay.collector").PatchAll(typeof(GuaranteedRecovery));
        var passenger = World.FindDrone(2).Native;
        vent = World.Doors.Where(d => d.IsAirlock && !d.IsDocked && !d.IsWelded && !d.IsDisconnected &&
            !d.Native.IsDead && d.Rooms.Length != 0 && !d.Rooms[0].IsBoardingVessel &&
            World.SalvageDrones.All(s => s.Native.CurrentRoom != d.Rooms[0].Native))
            .OrderBy(d => d.Rooms[0].ItemsOfType<LootItem>().Length).First();
        var room = vent.Rooms[0];
        foreach (var door in room.Doors.Where(d => d.State == DoorState.Open))
        {
            Ok(door.SetPower(true));
            Ok(door.Close());
        }
        Ok(room.Discover());
        Ok(room.SetExplored(true));
        foreach (var item in room.ItemsOfType<LootItem>())
        {
            item.Vaporize();
            room.Native.roomItems.Remove(item);
            var dungeon = DungeonManager.Instance;
            dungeon.LootItems = dungeon.LootItems.Where(x => x != item).ToArray();
        }
        Ok(World.SpawnSalvage(room, true, out var wreck));
        var body = wreck.Native;
        body.CanBeTowed = true;
        body.ignoreOnExit = false;
        if (!body.Found) body.droneUIObject.MakeVisible();
        Mark("rescued", WreckIdentity(body));
        for (int i = 0; i < 2; i++) Ok(Loot.Place(room, room.Center, out _));
        passenger.MoveToPosition(NavigationHelper.GetMainRoomWaypoint(room.Native).transform.position);
        passenger.CurrentCorridor = null;
        passenger.CurrentRoom = room.Native;
        Ok(vent.SetPower(true));
        if (Breach) return;
        var drops = new[] { DropItemType.Probe, DropItemType.Lure, DropItemType.StunBomb,
            DropItemType.Trap, DropItemType.ProximityMine };
        for (int i = 0; i < tools.Length; i++)
        {
            var carrier = i < 3 ? World.FindDrone(3).Native : passenger;
            int slot = i % 3;
            if (carrier.Upgrades[slot] != null) carrier.RemoveDroneUpgrade(slot, false);
            var gear = Install(carrier, slot, tools[i]);
            ((IStorageUpgrade)gear).OverrideQuantity(0);
            Check(carrier.Drop(drops[i], (IDropperUpgrade)gear,
                room.Center + Vector3.right * 0.15f * i, room.Native) != null, "Failed to deploy " + tools[i]);
        }
    }

    bool Stowed()
    {
        // Let Unity initialize the deployed items before opening the hatch.
        if (frames < 45 || !Together("prepared")) return false;
        if (Host && vent != null)
        {
            if (Breach) Ok(vent.Rooms[0].Impact("impact", 0, 0, 0));
            else
            {
                Check(!vent.Open().Succeeded, "Missing vacuum warning");
                Ok(vent.Open(true));
            }
            vent = null;
        }
        var collector = CollectorFrame.Current;
        if (collector?.collectedFleetDrones?.Count != 1 || collector.collectedLootableDrones?.Count != 1 ||
            Fleet.Members.Length != 2 || DroneManager.Instance.dronesList.Count != 2) return false;
        var passenger = collector.collectedFleetDrones.Single();
        Check(passenger.DroneNumber == 2 && passenger.IsInSpace && !passenger.isBeingPulledOut,
            "The passenger was pulled out twice");
        if (stowedAt < 0) stowedAt = Time.realtimeSinceStartup;
        if (Time.realtimeSinceStartup - stowedAt < 1.5f || !heardCollector) return false;
        if (!Breach) Check(collector.GetMissionStatusString().Contains("Probes: 1"), "Missing probe credit");
        return Together("stowed", RecoveryKey());
    }

    static string WreckIdentity(IDrone d) => d.DroneName + "/" + d.DroneVisualIndex + "/" +
        d.DVPName + "/" + d.DVPSeed + "/" + d.CSID + "/" + d.engineType + "/" + d.OriginalSpeed + "/" +
        d.TraitPitchOffset + "/" + d.TotalHitpoints + "/" + d.NumberOfUpgradeSlots;

    static string WrecksKey() => string.Join("|", World.SalvageDrones.Select(d => d.Native)
        .OrderBy(d => d.DroneNumber).Select(d => d.DroneNumber + "/" + WreckIdentity(d) + "/" + d.DVP.seed).ToArray());

    // Model 4 alone rolls a second time for the camera preset. Exercise
    // both variants even when the procedural fleet happens to omit it.
    [HarmonyPatch(typeof(DroneCharacteristics), nameof(DroneCharacteristics.Assign))]
    static class WreckCamera
    {
        static int remaining = 2;
        static void Postfix(IDrone __0, bool __1)
        {
            if (__1 || remaining == 0) return;
            __0.DroneVisualIndex = 4;
            __0.DVPName = --remaining == 1 ? "tron1.0" : "tron2.0";
        }
    }

    static void FillFleet()
    {
        new Harmony("test.coopplay.wreck").PatchAll(typeof(WreckCamera));
        int found = 0;
        foreach (var room in World.Rooms.Where(r => !r.IsBoardingVessel))
            for (int i = 0; i < 3; i++)
            {
                if (!World.SpawnSalvage(room, true, out var drone).Succeeded) break;
                if (!drone.Native.Found) drone.Native.droneUIObject.MakeVisible();
                drone.Native.CanBeTowed = true;
                if (++found == 5) return;
            }
        throw new Exception("Not enough salvage drones to trigger Fleet Full");
    }

    void DeclineOverflow(LocalPlayer player)
    {
        int owner = simulateRelay ? 1 : 0;
        if (!Seen("checked-warning", index))
        {
            if (Session.Hosting)
            {
                if (!Dialogs.Visible) return;
                Check(DialogUI.Instance.titleLabel.label.text == "Fleet Full", "Expected the capacity warning");
                Mark("overflow-time", Mathf.RoundToInt(MissionControl.Seconds * 1000).ToString());
            }
            if (!Seen("overflow-time", owner)) return;
            if (warningSince < 0) warningSince = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - warningSince < 2f) return;
            int clock = int.Parse(ReadMarker("overflow-time", owner));
            Check(Mathf.Abs(MissionControl.Seconds * 1000 - clock) < 75,
                "Mission clock advanced while waiting for Fleet Full");
            Mark("checked-warning");
        }
        if (!Together("checked-warning")) return;
        if (Session.Hosting && !Seen("declined", index))
        {
            AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.No });
            Mark("declined");
            return;
        }
        if (!Seen("kept-hull", index))
        {
            if (!Seen("declined", owner) || Dialogs.Visible || MissionControl.IsPaused ||
                frames < 90 || !Session.AllReady) return;
            Check(!GlobalSettings.CommandeeringShip && player.MyShip.InternalId == oldShip &&
                ShipSystems.Working(ShipUpgradeType.RemotePower) && Cargo.Get(Supply.Scrap) == priorScrap,
                "Declining the takeover changed the original fleet");
            Mark("kept-hull", HullKey() + "/" + Balances() + LoadoutKey());
        }
        if (!Together("kept-hull", ReadMarker("kept-hull", index))) return;
        if (Session.Hosting)
        {
            if (CancelTakeover)
            {
                GameSaveFile.Save("HNT_DISABLE", true);
                Ok(MissionControl.Extract());
            }
            else
            {
                Ok(Takeover.Review());
                Ok(Takeover.Confirm());
            }
        }
        Next();
    }

    static string RecoveryKey()
    {
        var collector = CollectorFrame.Current;
        var drone = collector.collectedFleetDrones.Single();
        var scrap = Traverse.Create(collector).Field("collectedScrap").GetValue<List<LootItem>>();
        return WreckIdentity(collector.collectedLootableDrones.Single()) + "/" +
            drone.InternalID + "/" + drone.DroneNumber + "/" + drone.IsInSpace + "/" + drone.IsDead + "/" +
            drone.VideoSignalLost + "/" + drone.CurrentHitPoints + "/" + scrap?.Count + "/" +
            collector.collectedIDrones?.Count + "/" + collector.GetMissionStatusString();
    }

    void SalvageTest()
    {
        Check(Session != null, "Lost session during salvage");
        if (Departure.Summary != null) capturedReport = Departure.Summary;
        if (step >= 18 && Dialogs.Visible)
        {
            Check(Host, "Guest blocked on a travel warning");
            if (!(bool)AccessTools.Field(typeof(DialogUI), "hasResult").GetValue(DialogUI.Instance))
                DialogUI.Instance.CloseDialog();
            return;
        }
        if (Session.Restoring || Session.Synchronizing || Session.ApplyingSnapshot && !holdConnection) return;
        if (step < 12 && (!Session.AllReady || !World.IsLoaded || !GlobalSettings.MissionStarted)) return;
        var player = GlobalSettings.GameState?.ThePlayer;
        switch (step)
        {
            case 7:
                if (!Together("salvage")) return;
                priorScrap = Cargo.Get(Supply.Scrap);
                oldShip = player.MyShip.InternalId;
                if (Host)
                {
                    ClearGeneratedEnemies();
                    if (CheckCapacity) FillFleet();
                    if (!Collecting)
                        foreach (var room in World.Rooms.Where(r => !r.IsBoardingVessel))
                        {
                            Ok(room.Discover());
                            Ok(room.SetExplored(true));
                        }
                }
                if (Collecting && index == 1) Focus(2);
                Next();
                break;
            case 8:
                if (Collecting)
                {
                    if (Session.Pilots.Owner(2) != 1 || !Together("passenger")) return;
                    if (Host)
                    {
                        // The host is watching the guest's drone. Collector
                        // preserves it after the native roster drops it.
                        Focus(2);
                        PrepareCargo();
                    }
                }
                else
                {
                    if (CheckCapacity && (World.SalvageDrones.Count(d => d.Native.Found && d.Native.CanBeTowed) < 5 ||
                        !Together("wrecks", WrecksKey()))) return;
                    var review = Takeover.Inspect();
                    if (!review.Eligible || !Together("eligible", review.Ship.Name + "/" + review.SlotChange + "/" +
                        review.ExcessScrap)) return;
                    if (Host)
                    {
                        Ok(Takeover.Review());
                        Ok(Takeover.Cancel());
                    }
                }
                Next();
                break;
            case 9:
                if (Collecting)
                {
                    if (!Stowed()) return;
                    if (Host || index == 1) Focus(0);
                }
                if (!Together("before-transfer")) return;
                if (Host && simulateRelay && !MissionControl.IsPaused) Ok(MissionControl.Pause());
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
                Check(Session.Hosting == (simulateRelay ? index == 1 : Host), "Unexpected owner after salvage");
                if (CheckCapacity) Check(WrecksKey() == ReadMarker("wrecks"), "Salvage drone changed during transfer");
                if (Collecting) Check(RecoveryKey() == ReadMarker("stowed"), "Lost cargo during host transfer");
                else Check(Takeover.Inspect().Eligible, "Lost commandeer eligibility");
                if (!Together("restored-salvage")) return;
                if (Session.Hosting)
                {
                    if (MissionControl.IsPaused) Ok(MissionControl.Resume());
                    if (Collecting)
                    {
                        // The capacity confirmation can be canceled and retried.
                        var collector = CollectorFrame.Current;
                        collector.ReclaimCollectedItems();
                        collector.ReclaimCollectedItems();
                        Check(World.FindDrone(1).Scrap == 2 && Fleet.Members.Length == 3, "Incorrect retry credit");
                    }
                    else Ok(Takeover.Review());
                }
                Next();
                break;
            case 12:
                if (!World.IsLoaded || frames < 100) return;
                if (Collecting && (Fleet.Members.Length != 3 || World.FindDrone(1).Scrap != 2 ||
                    !Together("reclaimed", RecoveryKey()))) return;
                if (Collecting && !Breach)
                    Check(RecoveredSupplies(DroneManager.Instance.dronesList.Cast<IDrone>()),
                        "Missing or duplicate Collector credit");
                if (Collecting && (!Together("before-exit-gear", DockedGearKey()) ||
                    !Together("before-exit-mounts", SavedModules()))) return;
                if (!Together("accept")) return;
                if (MissTakeover && !Session.Hosting && index == (simulateRelay ? 0 : 1))
                {
                    holdConnection = true;
                    Disconnect(Session);
                }
                Next();
                break;
            case 13:
                if (Session.Hosting)
                {
                    if (!Session.AllReady || Session.Count != count - (MissTakeover ? 1 : 0)) return;
                    if (Collecting)
                    {
                        // The game may warn about visible, untowed salvage.
                        var action = MissionControl.Extract();
                        if (!action.Succeeded && !Dialogs.Visible) action = MissionControl.Extract();
                        Check(action.Succeeded || Dialogs.Visible, "Extraction blocked " + action.Reason);
                    }
                    else Ok(Takeover.Confirm());
                }
                Next();
                break;
            case 14:
                if (CheckCapacity) DeclineOverflow(player);
                else Next();
                break;
            case 15:
                if (Session.Hosting && Dialogs.Visible)
                {
                    AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                        .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                    return;
                }
                if (TransferExit)
                {
                    if (!AllObserved("exit-started", Session.Stage == Stage.Exiting && World.IsLoaded &&
                        DungeonManager.Instance.IsExiting)) return;
                    if (Host) Mark("extract-owner");
                }
                Next();
                break;
            case 16:
                if (TransferExit && Session.Generation != 3) return;
                if (holdConnection)
                {
                    if (Seen("landed", simulateRelay ? 1 : 0)) holdConnection = false;
                    return;
                }
                if (World.IsLoaded || !Session.AllReady || Session.Stage != Stage.Map || Maps.SelectedShip == null) return;
                if (Session.Hosting) Mark("landed");
                if (Session.Count != count || Session.Reconnecting) return;
                if (TransferExit)
                {
                    // The original host must be able to publish the new fleet
                    // after giving up ownership and then taking it back.
                    Check(Session.Hosting == Host, "Extraction did not return to the original host");
                    if (!Together("repromoted-fleet", FleetKey())) return;
                }
                if (ScriptedTakeover && !CheckOpening()) return;
                Check(MissionControl.Last?.Outcome == (Collecting || CancelTakeover ? MissionOutcome.Extracted : MissionOutcome.Commandeered),
                    "Unexpected debrief");
                if (!Collecting) CheckBridge(ReadMarker("bridge"));
                if (Collecting)
                {
                    Check(!retiredVacuum, "Vacuum still active in a retiring scene");
                    Check(DockedGearKey() == ReadMarker("before-exit-gear"), "Derelict changed during extraction");
                    Check(SavedModules() == ReadMarker("before-exit-mounts"), "Saved mounts changed during extraction");
                    Check(Fleet.Members.Length == 4 && Cargo.Get(Supply.Scrap) == priorScrap + 2, "Wrong Collector payout");
                    var recovered = ReadMarker("rescued");
                    Check(player.Drones.Any(d => WreckIdentity(d) == recovered), "Changed recovered drone");
                    if (!Breach) Check(RecoveredSupplies(player.Drones), "Lost recovered supplies on return");
                    if (!Together("visuals", DroneRoster())) return;
                }
                else if (CancelTakeover)
                    Check(player.MyShip.InternalId == oldShip && Takeover.Last == null && transfers == 0 &&
                        ShipSystems.Working(ShipUpgradeType.RemotePower), "Canceled takeover survived extraction");
                else
                {
                    Check(player.MyShip.InternalId != oldShip && player.CurrentDockedDungeon.InternalId == oldShip,
                        "The player and docked hulls were not exchanged");
                    var transfer = Takeover.Last;
                    Check(transfer?.Before.ShipId == oldShip && transfer.After.ShipId == player.MyShip.InternalId &&
                        transfer.ModEquipment.Succeeded,
                        "Missing takeover record");
                    Check(transfers == (Session.Hosting ? 1 : 0), "Incorrect takeover event count " + transfers);
                    foreach (BaseShipUpgrade upgrade in player.MyShip.InstalledInventory.Items)
                        Check(UniverseSaveFile.Get(upgrade.GroupKey, "P", "") == "SHIP",
                            "Installed upgrade still saved on the derelict " + upgrade.UpgradeType);
                    Check(ManifestKey(transfer.Before) == ReadMarker(CheckCapacity ? "approval-2" : "approval-1",
                        simulateRelay ? 1 : 0), "The approved loadout changed during extraction");
                    if (!Together("transfer", ManifestKey(transfer.Before) + "/" + ManifestKey(transfer.After) +
                        "/" + transfer.ModEquipment.Status + "/" + transfer.ModEquipment.Reason)) return;
                    Check(Mathf.Abs(UniverseSaveFile.Get("PLAYER", "FAIL_NXT", -1f) -
                        player.MyShip.TimeOfNextVideoLoss) < 0.01f &&
                        Mathf.Abs(UniverseSaveFile.Get("PLAYER", "FAIL_NXT_WRN", -1f) -
                        player.MyShip.TimeOfNextWarningVideoLoss) < 0.01f, "Wrong saved video schedule");
                }
                if (!MissTakeover && !Together("report", capturedReport)) return;
                if (!Together("hulls", HullKey()) || !Together("orbits", OrbitKey())) return;
                if (!Together("fleet", SaveKey()) || !Together("totals", RunStats()) ||
                    !Together("result", FlightKey()) || !Together("chart", ChartKey())) return;
                Log("Landed " + player.MyShip.Name + " with " + Fleet.Members.Length + " drones and " +
                    (Cargo.Get(Supply.Scrap) - priorScrap) + " additional scrap");
                if (scenario != "takeover-late" || simulateRelay || trip == 2) Finish("PASS");
                else Next();
                break;
            case 17:
                // Two exchanges leave the same ship ID as one berth's new
                // occupant and another's original occupant. The first hull has
                // two empty mounts whose cleared slot numbers both read zero.
                var mounts = player.CurrentDockedDungeon.slotList;
                Check(mounts.Count >= 2 && mounts[0].SlotNumber == mounts[1].SlotNumber, "Missing cleared mounts");
                if (!Host && !Seen("next-hull", index))
                {
                    mounts[1].NumMissions = 15;
                    mounts[1].BreakProbability = 7.5f;
                }
                if (!Together("next-hull")) return;
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Reserve, 30));
                    if (count == 4)
                    {
                        Ok(Cargo.Set(Supply.Jump, 100));
                        var destination = Travel.Routes(true, true).Where(r => r.System.Dungeons == null &&
                            r.System.NumberOfDungeons > 0).OrderBy(r => r.Days).First().System;
                        Mark("new-system", destination.InternalId.ToString());
                        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                        Ok(Travel.Jump(destination));
                    }
                }
                Next();
                break;
            case 18:
                if (Travel.IsMoving || !Session.AllReady) return;
                if (count == 4 && (!Seen("new-system") ||
                    Maps.CurrentSystem?.InternalId.ToString() != ReadMarker("new-system"))) return;
                if (count != 4 && player.CurrentDockedDungeon.slotList[1].NumMissions == 15) return;
                if (Host && Maps.View == GalaxyMapState.StarSystems)
                {
                    Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                    return;
                }
                if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null) return;
                if (count == 4 && !Seen("second-system", index)) WatchScanner();
                if (!Together("second-system", ChartKey())) return;
                if (Host)
                {
                    // The first visit in the new system can deliver a warning
                    // in the same frame as the change of dock.
                    if (count == 4) PrepareScannerWarning();
                    var next = Travel.Routes(false, true).Where(r => !r.Destination.HaveVisited &&
                        !r.Destination.IsQuarantined && r.Destination.DungeonType == DungeonTypeEnum.Derelict)
                        .OrderBy(r => r.Days).First().Destination;
                    Mark("target", next.InternalId.ToString());
                    Ok(Maps.Select(next));
                    Ok(Travel.Visit(next));
                }
                Next();
                break;
            case 19:
                if (!Seen("target") || Travel.IsMoving || !Session.AllReady || Maps.SelectedShip == null ||
                    player.CurrentDockedDungeon != Maps.SelectedShip ||
                    player.CurrentDockedDungeon.InternalId.ToString() != ReadMarker("target") ||
                    !Together("arrived", SaveKey())) return;
                if (count == 4)
                    Check(scannerWarnings == (Host ? 0 : 1), "Scanner warning lost or duplicated during travel");
                trip++;
                markerPrefix = "second-";
                capturedReport = null;
                approvals = transfers = 0;
                step = 3;
                Next();
                break;
        }
    }

    void ResumeTakeover()
    {
        if (!Session.AllReady || Session.ApplyingSnapshot || Maps.SelectedShip == null) return;
        string original = scenario.Substring(0, scenario.Length - "-resume".Length);
        var prior = Path.Combine(Path.GetDirectoryName(sync), original);
        string prefix = original == "takeover-late" ? "second-" : "";
        if (Collecting)
        {
            Check(DroneRoster() == File.ReadAllText(Path.Combine(prior, "visuals-0")), "Drone changed after reload");
            // The native map loads the derelict's live inventory on boarding.
            Check(SavedModules() == File.ReadAllText(Path.Combine(prior, "before-exit-mounts-0")),
                "Derelict changed after reload");
        }
        else CheckBridge(File.ReadAllText(Path.Combine(prior, prefix + "bridge-0")));
        Check(SaveKey() == File.ReadAllText(Path.Combine(prior, prefix + "fleet-0")), "Changed fleet after reopening the hosted save");
        Check(GalaxySaveFile.Get(Maps.CurrentSystem.GroupKey, "VISITED", false), "Missing system visit on reload");
        if (original == "takeover-late")
        {
            var exchanged = Maps.Systems.Where(s => s.Dungeons != null).SelectMany(s => s.Dungeons)
                .Where(d => MapManifest.Origin(d) != d.InternalId).ToArray();
            Check(exchanged.Length == 2 && exchanged.Select(s => s.Parent).Distinct().Count() == (count == 4 ? 2 : 1),
                "Lost a previous exchange");
            foreach (var ship in exchanged)
            {
                Check(GalaxySaveFile.Get(ship.GroupKey, "P", "") == ship.Parent.GroupKey, "Wrong parent for " + ship.Name);
                string selection = GalaxySaveFile.Get(ship.Parent.GroupKey, "LAST_SELECTED_ID", "");
                Check(selection.Length == 0 || ship.Parent.Dungeons.Exists(s => s.GroupKey == selection),
                    "Selected a ship from another system");
            }
        }
        if (ScriptedTakeover && !CheckOpening()) return;
        if (!Session.ScriptedOpening)
            Check(UniverseSaveFile.GetAllGroups("OBJN_", "P", "SYS_NURSERY").Count == 0,
                "Procedural ships in the tutorial save");
        if (!Together("reopened", SaveKey()) || !Together("ships", ChartKey()) ||
            !Together("hulls", HullKey()) || !Together("orbits", OrbitKey()) ||
            !Together("history", FlightLogKey())) return;
        Log("Reopened the hosted save with matching hulls and equipment");
        Finish("PASS");
    }
}
