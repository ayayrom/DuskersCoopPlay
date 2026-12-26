using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    // Before the first crossing the ordinary universe page can be empty.
    // Check the actual visible nodes when selecting a gate destination.
    bool GateKeys(string marker)
    {
        if (!Seen(marker, index))
        {
            if (!Maps.Universe.IsInTravelMode || Maps.View != GalaxyMapState.Universe) return false;
            string keys = MapKeys();
            Check(keys.Length != 0, "No visible galaxies at the gate");
            Mark(marker, keys);
        }
        return Together(marker, ReadMarker(marker, index));
    }

    int priorRepairs;
    bool gateVerified, visitingMerchant;

    static string ChartKey()
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            StarChart.Write(writer);
            return Convert.ToBase64String(stream.ToArray());
        }
    }

    // A matching gate destination alone can hide a different universe map.
    // Compare the actual menu order and galaxy references as well as the save.
    static string ConstellationKey()
    {
        var menu = Maps.Universe;
        var groups = (System.Collections.Generic.List<UniverseConstelation>)
            AccessTools.Field(typeof(UniverseMapManager), "constelationList").GetValue(menu);
        var rows = groups.Select(group => group.GroupKey + "/" + group.name + "/" +
            UniverseSaveFile.Get(group.GroupKey, "GX_CT", -1) + "/" + UniverseSaveFile.Get(group.GroupKey, "GX_LAST", ""));
        var links = Maps.Galaxies.OrderBy(g => g.InternalID).Select(g => g.InternalID + "/" +
            groups.IndexOf(g.constellation) + "/" + UniverseSaveFile.Get(g.GroupKey, "P", ""));
        return menu.CurrentConstelation?.GroupKey + "/" + string.Join("|", rows.Concat(links).ToArray());
    }

    void NameConstellation()
    {
        var menu = Maps.Universe;
        var type = typeof(UniverseMapManager);
        Check(menu.CurrentConstelation != null, "No constellation after the first crossing");
        AccessTools.Field(type, "HighlightedConstelation").SetValue(menu, menu.CurrentConstelation);
        AccessTools.Method(type, "EditConstelationButtonPressed").Invoke(menu, null);
        Check(menu.isEditingConstellationProperties == Host, "Wrong constellation editor access");
        AccessTools.Field(type, "editTextConstellation").SetValue(menu, Host ? "Oriole" : "Finch");
        AccessTools.Method(type, "SaveConstelationButtonPressed").Invoke(menu, null);
        Check(menu.CurrentConstelation.name != "Finch", "Guest renamed a constellation");
    }

    static void CrossGate()
    {
        var map = Maps.Universe;
        var destination = Maps.GateDestination(Maps.CurrentSystem);
        map.SelectNode(destination);
        map.JumpToHighlightedNode(destination);
        Check(map.IsInSnapshotMode, "Gate confirmation did not start");
        // Headless games can miss the draw that advances the transition.
        map.Draw();
    }

    void ResumeAtGate()
    {
        Check(Session != null, "Disconnected after loading a gate save");
        if (gateVerified)
        {
            ReturnThroughGate();
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || !Session.AllReady || Travel.IsMoving ||
            Maps.Universe.IsJumpingToGalaxy || Maps.SelectedShip == null || frames < 120) return;
        string prior = Path.Combine(Path.GetDirectoryName(sync), "galaxy");
        string expected = File.ReadAllText(Path.Combine(prior, "far-side-0"));
        string actual = SaveKey();
        Check(actual == expected, "Saved arrival " + expected + " resumed as " + actual);
        Check(GameSaveFile.Get("NC", false), "Resumed at a gate without completing the nursery");
        Check(StorylineManager.Instance.Pandemic.ReadStatus().StepA == ObjectiveManual.StepStateEnum.CompletedExisting,
            "Saved objective lost at gate");
        if (!Together("gate-resumed", actual) || !Together("gate-constellations", ConstellationKey()) ||
            !Together("gate-chart", ChartKey())) return;
        Check(Maps.Universe.CurrentConstelation?.name == "Oriole", "Lost constellation name on reopen");
        Log("Resumed gate arrival, objective and chart " + actual);
        gateVerified = true;
        if (scenario == "expedition") return;
        if (simulateRelay && Host) Mark("change");
        Next();
    }

    // The guest skipped the first galaxy when joining the saved run.
    // On a relay transfer it must now supply that galaxy to the old host.
    void ReturnThroughGate()
    {
        if (!Session.Hosting) Session.FollowHost = true;
        if (Session.Restoring || GameSync.Rebuilding || Session.ApplyingSnapshot || !Session.AllReady ||
            simulateRelay && Session.Generation != 2 || Travel.IsMoving || Maps.Galaxy == null ||
            Maps.CurrentSystem == null || Maps.Universe.IsJumpingToGalaxy) return;
        if (Session.Hosting && Maps.View == GalaxyMapState.StarSystems)
        {
            Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            return;
        }
        switch (step)
        {
            case 5:
                if (Maps.View != GalaxyMapState.Dungeons || !Together("return-owner", SaveKey())) return;
                galaxyTarget = Maps.GateDestination(Maps.CurrentSystem).InternalID;
                if (Session.Hosting) Ok(Travel.RequestGate());
                Next();
                break;
            case 6:
                if (!GateKeys("return-keys") || !Together("return-gate", galaxyTarget.ToString())) return;
                if (Session.Hosting) CrossGate();
                Next();
                break;
            case 7:
                if (Maps.Galaxy.InternalID != galaxyTarget || Maps.View != GalaxyMapState.Dungeons ||
                    Maps.SelectedShip == null || frames < 180 || Maps.Universe.IsInTravelMode) return;
                Check(Maps.Systems.Any(s => s.Name == "Perch"), "Lost the previous galaxy's named system");
                var shop = Path.Combine(Path.Combine(Path.GetDirectoryName(sync), "galaxy"), "merchant-0");
                if (File.Exists(shop) && !Seen("stock-returned", index))
                {
                    string inventory = File.ReadAllText(shop);
                    Check(SavedStock(inventory.Split('/')[0]) == inventory, "Lost trading stock across the gate");
                    Mark("stock-returned");
                    Log("Recovered trading inventory in the previous galaxy");
                }
                Check(Maps.Universe.CurrentConstelation?.name == "Oriole", "Gate return split the constellation");
                if (!Together("return-ship", SaveKey()) || !Together("return-constellations", ConstellationKey()) ||
                    !Together("return-chart", ChartKey()) ||
                    !SameScans("return-scans")) return;
                Log("Returned across the gate to the saved system after reopening the campaign");
                Finish("PASS");
                return;
        }
    }

    void GalaxyTest()
    {
        Check(Session != null, "Disconnected at gate");
        if (Travel.IsMoving || Maps.Galaxy == null || !Session.AllReady || Maps.CurrentSystem == null ||
            Maps.Universe.IsJumpingToGalaxy) return;
        var player = GlobalSettings.GameState.ThePlayer;
        var arc = StorylineManager.Instance.Pandemic;
        switch (step)
        {
            case 4:
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Jump, 100));
                    Ok(Cargo.Set(Supply.Reserve, 100));
                    Maps.Galaxy.name = "Gannet";
                    Maps.CurrentSystem.Name = "Perch";
                    LogManager.LogDataFile.SaveValue(arc.StringId, "stepA", (int)ObjectiveManual.StepStateEnum.CompletedExisting);
                    StorylineObjectivesRefresher.Refresh();
                }
                Next();
                break;
            case 5:
                if (Maps.Galaxy.name != "Gannet" || Maps.CurrentSystem.Name != "Perch" ||
                    arc.ReadStatus().StepA != ObjectiveManual.StepStateEnum.CompletedExisting ||
                    !ObjectiveManual.DoesObjectiveExist(arc.StringId)) return;
                if (!Seen("journal", index))
                {
                    AccessTools.Method(typeof(GalaxyMapManager), "ObjectivesButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                    var ui = ObjectivesUI.Instance;
                    Check(ui.GetEntryObject(arc.StringId, "stepA")?.EntryUIItem?.IsDimmed == true, "Undimmed objective");
                    var pages = ui.GetCategoryObject("log").EntryItemList;
                    Check(pages.Count > 0, "Missing unfiled log");
                    Mark("journal", pages.Count.ToString());
                    ui.Hide();
                }
                if (!Together("journal", ReadMarker("journal", index))) return;
                if (!Seen("corrupt-chart", index))
                {
                    if (!Together("chart", ChartKey())) return;
                    Mark("corrupt-chart");
                    if (!Host)
                    {
                        priorRepairs = Sync.Checks.Divergences;
                        Maps.Galaxy.name = "Lost";
                        Maps.CurrentSystem.Name = "Unknown";
                        return;
                    }
                }
                if (!Host && !Seen("corrupt-objective", index))
                {
                    if (Sync.Checks.Divergences == priorRepairs) return;
                    Check(Sync.Checks.Reason == "Chart or objective mismatch", "Chart drift went undetected");
                    Mark("corrupt-objective");
                    priorRepairs = Sync.Checks.Divergences;
                    LogManager.LogDataFile.SaveValue(arc.StringId, "stepA", 0);
                    return;
                }
                if (!Host && !Seen("corrupt-mod", index))
                {
                    if (Sync.Checks.Divergences == priorRepairs || arc.ReadStatus().StepA != ObjectiveManual.StepStateEnum.CompletedExisting) return;
                    Check(Sync.Checks.Reason == "Chart or objective mismatch", "Story drift went undetected");
                    Mark("corrupt-mod");
                    priorRepairs = Sync.Checks.Divergences;
                    sharedMarker = 1;
                    return;
                }
                if (!Host && (Sync.Checks.Divergences == priorRepairs || sharedMarker != 37) || !Together("repaired-chart", ChartKey())) return;
                if (!Host) Check(Sync.Checks.Reason == "Shared mod state mismatch", "Mod drift went undetected");
                Log("Chart, objective and registered mod state restored separately before departure");
                var post = Maps.Locations.OfType<TradingPostInfo>().FirstOrDefault();
                visitingMerchant = post != null;
                if (Host)
                {
                    if (!visitingMerchant) Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                    else if (post != Trading.Current) Ok(Travel.Visit(post));
                }
                Next();
                break;
            case 6:
                if (visitingMerchant)
                {
                    if (!Seen("merchant", index))
                    {
                        var merchant = Trading.Current;
                        if (merchant == null || Maps.SelectedShip != merchant || !Session.AllReady) return;
                        if (Host && !merchant.HaveVisited)
                        {
                            OpenPost();
                            Ok(Trading.SetStock(Supply.Jump, 7));
                            Ok(Trading.SetStock(Supply.Reserve, 0));
                            Ok(Trading.StockUpgrade(ShipUpgradeType.LongRangeScanner));
                        }
                        if (!TradeUI.Instance.IsShowing || merchant.Inventory.JumpFuel != 7 || Trading.Stock.Length == 0) return;
                        Mark("merchant", SavedStock(merchant.GroupKey));
                    }
                    if (!Together("merchant", ReadMarker("merchant", index))) return;
                    visitingMerchant = false;
                    if (Host)
                    {
                        GalaxyMapManager.Instance.CloseTradingPostButtonPressed();
                        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                    }
                    return;
                }
                if (Maps.View != GalaxyMapState.StarSystems) return;
                var gateSystem = Maps.CurrentSystem.HasStargate ? Maps.CurrentSystem :
                    Travel.Routes(true, true).Where(r => r.System.HasStargate).OrderBy(r => r.Days).First().System;
                systemTarget = gateSystem.InternalId;
                if (!Together("gate-system", systemTarget.ToString())) return;
                if (Host)
                {
                    if (gateSystem != Maps.CurrentSystem) Ok(Travel.Jump(gateSystem));
                    else Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                }
                Next();
                break;
            case 7:
                if (Maps.CurrentSystem.InternalId != systemTarget) return;
                if (Host && Maps.View == GalaxyMapState.StarSystems) Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || Maps.Locations.Length == 0) return;
                var gate = Maps.Locations.First(d => d.DungeonType == DungeonTypeEnum.Stargate);
                shipTarget = gate.InternalId;
                if (!Together("gate", shipTarget.ToString())) return;
                if (Host && gate != player.CurrentDockedDungeon) Ok(Travel.Visit(gate));
                Next();
                break;
            case 8:
                if (player.CurrentDockedDungeon?.InternalId != shipTarget || !Together("gate-dock", Balances())) return;
                var other = Maps.GateDestination(Maps.CurrentSystem);
                galaxyTarget = other.InternalID;
                if (!Host)
                {
                    Maps.Universe.BeginJumpToGalaxy(Maps.Galaxy, other);
                    Check(!Maps.Universe.IsJumpingToGalaxy && !Travel.RequestGate().Succeeded, "Guest jumped the gate");
                }
                if (!Together("checked-gate", galaxyTarget.ToString())) return;
                if (Host) Ok(Travel.RequestGate());
                Next();
                break;
            case 9:
                if (!GateKeys("outbound-keys") || !Together("travel-mode")) return;
                Log("Crossing " + Maps.Galaxy.InternalID + " to " + galaxyTarget);
                if (Host) CrossGate();
                Next();
                break;
            case 10:
                if (Host && Maps.Galaxy.InternalID == galaxyTarget && Maps.View == GalaxyMapState.StarSystems)
                {
                    Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                    return;
                }
                if (Maps.Galaxy.InternalID != galaxyTarget || player.CurrentDockedDungeon == null ||
                    Maps.View != GalaxyMapState.Dungeons || frames < 180 || Maps.Universe.IsInTravelMode) return;
                Check(player.CurrentDockedDungeon.DungeonType == DungeonTypeEnum.Stargate &&
                    arc.ReadStatus().StepA == ObjectiveManual.StepStateEnum.CompletedExisting, "Arrival or objective lost");
                if (!Together("far-side", SaveKey()) || !Together("new-constellations", ConstellationKey()) ||
                    !Together("new-chart", ChartKey())) return;
                Next();
                break;
            case 11:
                if (!Together("before-rename")) return;
                NameConstellation();
                Next();
                break;
            case 12:
                if (Maps.Universe.CurrentConstelation?.name != "Oriole" ||
                    !Together("renamed-constellation", ConstellationKey())) return;
                Log("Matched chart, received logs, completed objective and gate arrival " + SaveKey());
                Finish("PASS");
                break;
        }
    }
}
