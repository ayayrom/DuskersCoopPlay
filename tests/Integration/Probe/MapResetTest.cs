using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int resetSeed, resetEpoch, travelDay;

    // Let the first host snapshot arrive before the guest's initial map
    // update. That update appends a log entry of its own.
    [HarmonyPatch(typeof(GalaxyMapManager), "DoUpdate")]
    static class DelayFirstMap
    {
        static float release;

        static bool Prefix()
        {
            if (!GlobalSettings.FirstTimeIn || NativePiloting.Game == null) return true;
            if (release == 0) release = Time.realtimeSinceStartup + 2.5f;
            return Time.realtimeSinceStartup >= release;
        }
    }

    // Both known openings have a boardable derelict. The pause menu must
    // replace the seed, including when the reset starts inside a mission.
    [HarmonyPatch(typeof(Session), nameof(Session.NewSeed))]
    static class ReplayReset
    {
        static void Postfix(ref int __result)
        {
            if (NativePiloting.Game != null) __result = NativePiloting.Game.Seed == 32711 ? 610260618 : 32711;
        }
    }

    static string RunStats() => StatisticsKey() + "/" + GameSaveFile.Get("PLAYS", 0) + "/" +
        UniverseSaveFile.Get("UNIVERSE_PLAYS", 0) + "/" + GlobalSettings.NumUniversePlays + "/" +
        GameSaveFile.Get("RESETS", 0) + "/" + Campaign.BestDays + "/" + FlightLogKey();

    static string OrbitKey()
    {
        var map = GalaxyMapManager.Instance;
        return MapKeys() + "/" + string.Join("/", Maps.CurrentSystem.Dungeons.OrderBy(d => d.InternalId).Select(d =>
        {
            var node = map.GetNodeFromDungeonInfo(d);
            var orbit = Traverse.Create(node);
            return d.InternalId + ":" + orbit.Field("orbitLineKey").GetValue<string>() + ":" +
                orbit.Field("orbitRot").GetValue<float>().ToString("R");
        }).ToArray());
    }

    void ResetCampaign()
    {
        Check(Session != null, "Lost the crew during a campaign reset");
        if (holdConnection)
        {
            if (Seen("reset-complete")) holdConnection = false;
            return;
        }
        if (!Session.AllReady || Session.ApplyingSnapshot || Travel.IsMoving) return;
        if (scenario == "reset-resume")
        {
            BoardAfterReset();
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null) return;
        switch (step)
        {
            case 4:
                if (GlobalSettings.FirstTimeIn || MissionLog.Reading) return;
                var log = LogManager.LogDataFile;
                if (!Together("intro", log.GetValue("LAST_LOG_ID", 0) + "/" +
                    log.GetGroupsByName("LOG_").Count())) return;
                if (!Host && !Seen("checked-menu", index))
                {
                    Ok(GameMenus.Pause());
                    var reset = Rows.Select(row => row?.Text?.underlyingMenuItem)
                        .FirstOrDefault(item => item?.ShortcutKey == KeyCode.R);
                    Check(reset != null && reset.Disabled, "Guest can initiate a campaign reset");
                    var menu = PauseMenu.Instance;
                    menu.PerformFullReset();
                    Check(PauseMenu.Instance == menu && !GlobalSettings.FirstTimeIn, "Guest reset the campaign");
                    Ok(GameMenus.Back());
                    Mark("checked-menu");
                }
                if (!Together("before-reset", SaveKey())) return;
                resetSeed = Session.Seed == 32711 ? 610260618 : 32711;
                travelDay = Campaign.DaysAlive;
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Reserve, 31));
                    Ok(Cargo.Set(Supply.Jump, 50));
                    Ok(Cargo.Set(Supply.Scrap, 11));
                    var next = Travel.Routes(false, true).OrderBy(r => r.Days).First().Destination;
                    Ok(Maps.Select(next));
                    Ok(Travel.Visit(next));
                }
                Next();
                break;
            case 5:
                if (Campaign.DaysAlive == travelDay || !Together("traveled", SaveKey())) return;
                resetEpoch = Session.Epoch;
                if (Host) AccessTools.Method(typeof(GalaxyMapManager), "PauseMenuReset").Invoke(GalaxyMapManager.Instance, null);
                Next();
                break;
            case 6:
            case 7:
            case 8:
            case 9:
                if (Session.ResetEpoch <= resetEpoch || frames < 90) return;
                var kind = step == 6 ? RunReset.Player : step == 7 ? RunReset.Galaxy :
                    step == 8 ? RunReset.Full : RunReset.Universe;
                Check(Session.LastReset == kind && Campaign.Seeded && Campaign.UniverseSeed == Session.Seed &&
                    Determinism.Seed == Session.Seed,
                    "Mismatched reset or universe seed");
                if (!Together("reset-orbits-" + kind, OrbitKey()) ||
                    !Together("reset-fleet-" + kind, SaveKey()) || !Together("reset-stats-" + kind, RunStats()) ||
                    !Together("reset-chart-" + kind, ChartKey())) return;
                if (Host && Enumerable.Range(1, count - 1).Any(i => !Seen("verified-" + kind, i))) return;
                Mark("verified-" + kind);
                Log("Shared " + kind + " reset at " + Session.Ship + " in universe " + Session.Seed);
                if (step == 9)
                {
                    Check(Session.Seed == resetSeed, "Reset did not select the requested universe");
                    if (Host) Check(CampaignSlot.List().Single().Seed == resetSeed, "Saved under the wrong seed");
                    if (!Together("before-disconnect", SaveKey())) return;
                    resetSeed = Session.Seed == 32711 ? 610260618 : 32711;
                    resetEpoch = Session.ResetEpoch;
                    if (index == 1)
                    {
                        holdConnection = true;
                        Disconnect(Session);
                    }
                    Next();
                    return;
                }
                resetEpoch = Session.Epoch;
                if (Host)
                {
                    if (step == 6) Ok(Campaign.Reset(CampaignReset.Galaxy));
                    if (step == 7) AccessTools.Method(typeof(GalaxyMapManager), "PauseMenuFullReset")
                        .Invoke(GalaxyMapManager.Instance, null);
                    if (step == 8) Ok(Campaign.Reset(CampaignReset.Universe, resetSeed));
                }
                Next();
                break;
            case 10:
                // A returning player sees only the last reset. That reset
                // can refer to a universe they have never loaded.
                if (Host)
                {
                    if (Session.Count != count - 1) return;
                    if (Session.ResetEpoch == resetEpoch)
                    {
                        Ok(Campaign.Reset(CampaignReset.Universe, resetSeed));
                        return;
                    }
                    if (Session.LastReset == RunReset.Universe)
                    {
                        Ok(Campaign.Reset(CampaignReset.Player));
                        return;
                    }
                    Check(Session.LastReset == RunReset.Player, "Unexpected second reset");
                    Mark("reset-complete");
                }
                else if (!Seen("reset-complete")) return;
                Next();
                break;
            case 11:
                if (Session.Count != count || Session.Reconnecting || frames < 90) return;
                Check(Session.LastReset == RunReset.Player && Session.Seed == resetSeed &&
                    Campaign.UniverseSeed == resetSeed && Determinism.Seed == resetSeed,
                    "Missed the universe change while disconnected");
                if (!Together("new-universe", SaveKey()) || !Together("returned-orbits", OrbitKey()) ||
                    !Together("returned-stats", RunStats()) || !Together("returned-chart", ChartKey())) return;
                Log("Rejoined after a universe reset followed by a player reset");
                Finish("PASS");
                break;
        }
    }

    void BoardAfterReset()
    {
        switch (step)
        {
            case 4:
                if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || frames < 100) return;
                string prior = Path.Combine(Path.GetDirectoryName(sync), "map-reset");
                Check(SaveKey() == File.ReadAllText(Path.Combine(prior, "new-universe-0")), "Wrong reopened universe");
                if (!Together("reopened", ChartKey()) || !Together("resumed-stats", RunStats()) ||
                    !SameScans("reopened-scans")) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 5:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Together("reset-boarding")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 6:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Terminal.Available ||
                    !Together("reset-layout", World.Rooms.Length + "/" + World.Doors.Length + "/" + MissionLog.Briefing)) return;
                if (index == 1) Issue("open " + World.DockedAirlock.Label);
                Next();
                break;
            case 7:
                if (World.DockedAirlock.State != DoorState.Open || !Together("reset-entry")) return;
                Log("Reopened the reset universe, boarded and accepted a guest command");
                resetSeed = Session.Seed;
                if (Host)
                {
                    Ok(GameMenus.Pause());
                    Select(KeyCode.R);
                    Check(Dialogs.Visible, "Reset confirmation missing");
                    AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                        .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                }
                Next();
                break;
            case 8:
                if (Session.LastReset != RunReset.NewRun || World.IsLoaded || Maps.SelectedShip == null ||
                    Maps.View != GalaxyMapState.Dungeons || MissionLog.Reading || frames < 100) return;
                Check(Session.Seed != resetSeed && Session.Seed == Campaign.UniverseSeed &&
                    Determinism.Seed == Session.Seed && Campaign.Seeded, "Pause reset lost its new seed");
                if (Host) Check(CampaignSlot.List().Single().Seed == Session.Seed, "Stale save slot after reset");
                if (!Together("fresh-orbits", OrbitKey()) ||
                    !Together("fresh-fleet", SaveKey()) || !Together("fresh-chart", ChartKey()) ||
                    !Together("fresh-stats", RunStats())) return;
                if (!Seen("advisory", index))
                {
                    // Leave the reset tips open on guests when the host boards.
                    if (Host)
                    {
                        if (Dialogs.Visible)
                            AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                                .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.OK });
                        if (Manual.IsVisible) Manual.IsVisible = false;
                    }
                    else if (!Dialogs.Visible) Ok(Dialogs.Warn("Advisory", "Review reset tips"));
                    Mark("advisory");
                }
                if (!Together("advisory")) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 9:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Together("after-advisory")) return;
                Check(!Dialogs.Visible && !Manual.IsVisible, "Reset tips blocked the next boarding");
                Log("Confirmed a new universe from the mission pause menu and boarded through the guest advisory");
                Finish("PASS");
                break;
        }
    }
}
