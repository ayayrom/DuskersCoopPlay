using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    int priorRepairs;
    bool gateVerified;

    static string ChartKey()
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            StarChart.Write(writer);
            return Convert.ToBase64String(stream.ToArray());
        }
    }

    void ResumeAtGate()
    {
        Check(Session != null, "Disconnected after loading a gate save");
        if (Maps.View != GalaxyMapState.Dungeons || !Session.AllReady || Travel.IsMoving ||
            Maps.Universe.IsJumpingToGalaxy || Maps.SelectedShip == null || frames < 120) return;
        string prior = Path.Combine(Path.GetDirectoryName(sync), "galaxy");
        string expected = File.ReadAllText(Path.Combine(prior, "far-side-0"));
        string actual = SaveKey();
        Check(actual == expected, "Saved arrival " + expected + " resumed as " + actual);
        Check(GameSaveFile.Get("NC", false), "Resumed at a gate without completing the nursery");
        Check(StorylineManager.Instance.Pandemic.ReadStatus().StepA == ObjectiveManual.StepStateEnum.CompletedExisting,
            "Saved objective lost at gate");
        if (!Together("gate-resumed", actual) || !Together("gate-chart", ChartKey())) return;
        Log("Resumed gate arrival, objective and chart " + actual);
        gateVerified = true;
        if (scenario != "expedition") Finish("PASS");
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
                if (Host) Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                Next();
                break;
            case 6:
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
                if (!Maps.Universe.IsInTravelMode || Maps.View != GalaxyMapState.Universe ||
                    !Together("travel-mode")) return;
                Log("Crossing " + Maps.Galaxy.InternalID + " to " + galaxyTarget);
                if (Host)
                {
                    // Skip the screenshot animation on headless builds.
                    GalaxyMapManager.Instance.ExternalConfirmJump();
                    Maps.Universe.BeginJumpToGalaxy(Maps.CurrentSystem);
                    Maps.Universe.EndTravelMode();
                }
                Next();
                break;
            case 10:
                if (Maps.Galaxy.InternalID != galaxyTarget || player.CurrentDockedDungeon == null ||
                    Maps.View != GalaxyMapState.Dungeons || frames < 180 || Maps.Universe.IsInTravelMode) return;
                Check(player.CurrentDockedDungeon.DungeonType == DungeonTypeEnum.Stargate &&
                    arc.ReadStatus().StepA == ObjectiveManual.StepStateEnum.CompletedExisting, "Arrival or objective lost");
                if (!Together("far-side", SaveKey()) || !Together("new-chart", ChartKey())) return;
                Log("Matched chart, received logs, completed objective and gate arrival " + SaveKey());
                Finish("PASS");
                break;
        }
    }
}
