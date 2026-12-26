using System.Collections.Generic;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static string DifficultyKey()
    {
        var preset = DifficultyPreset.Current;
        return preset.Scrap + "/" + preset.UpgradeWear + "/" + preset.Slime + "/" + preset.Radiation + "/" +
            preset.Vents + "/" + preset.BlockingDrones + "/" + preset.ObstaclesInStartRoom + "/" +
            preset.ObstaclesInOtherRooms + "/" + preset.EasyFirstGalaxy + "/" + preset.AirlockWarnings + "/" +
            preset.ResetEnemies + "/" + preset.EnemyReticles + "/" + preset.AbnormalRevisits + "/" +
            GameSaveFile.Get("D_SFTRST", false) + "/" + GameSaveFile.Get("HARD", false) + "/" +
            GameSaveFile.Get("MSG_SUP_DISDRONEWARN", false) + "/" + UniverseSaveFile.Get("ESY_GLXY", false);
    }

    void CheckDifficultyMenu()
    {
        Ok(GameMenus.Pause());
        Select(KeyCode.O);
        var difficulty = Rows.Select(row => row?.Text?.underlyingMenuItem)
            .FirstOrDefault(item => item?.ShortcutKey == KeyCode.D);
        Check(difficulty != null && difficulty.Disabled == !Session.Hosting, "Wrong difficulty menu access");
        Ok(GameMenus.Back());
        Ok(GameMenus.Back());
    }

    // Compare dormant systems as well as the current map. The next host
    // can enter any of them before the original host reconnects.
    sealed class DestinationFile : SettingsFile
    {
        public DestinationFile(int id)
        {
            string path = Path.Combine(GameFileHelper.GetCurrentDataUniverseLocation(), "gd_" + id + ".txt");
            Check(File.Exists(path) && LoadSettingFile(path), "Missing galaxy " + id);
        }
    }

    static string DestinationKey()
    {
        var targets = new List<string>();
        foreach (var node in Maps.Galaxies)
        {
            var file = new DestinationFile(node.InternalID);
            foreach (var group in file.GetGroupsByName("SYS_").Concat(file.GetGroupsByName("OBJ_")))
                targets.Add(node.InternalID + "/" + group + "/" + file.GetSetting(group, "P", "") + "/" +
                    file.GetSetting(group, "SEED_D", 0) + "/" + file.GetSetting(group, "DTYPE", 0) + "/" +
                    file.GetSetting(group, "SP", 0) + "/" + file.GetSetting(group, "AI", 0) + "/" +
                    file.GetSetting(group, "OBJPAN", 0) + "/" + file.GetSetting(group, "px30", 0) + "/" +
                    file.GetSetting(group, "PD1", 0));
        }
        var hunt = GalaxyProcessor.ObjectiveFile;
        foreach (var key in hunt.GetGroupsByName("RO_"))
            targets.Add(key + "/" + hunt.GetSetting(key, "SYS", "") + "/" + hunt.GetSetting(key, "GXY", ""));
        targets.Sort(System.StringComparer.Ordinal);
        return string.Join("\n", targets.ToArray());
    }

    static string StoryKey()
    {
        var file = GalaxyProcessor.ObjectiveFile;
        return GameSaveFile.Get("SP", "scn1", false) + "/" + GameSaveFile.Get("SP", "scn2", false) + "/" +
            GameSaveFile.Get("SP", "scn3", false) + "/" + file.GetSetting("LOG_2", "VIEWED", false) + "/" +
            file.GetSetting("LOG_3", "VIEWED", false) + "/" + file.GetSetting("COMPLETED", false);
    }

    static string ScoreKey()
    {
        int seed = UnityEngine.Random.seed;
        try
        {
            UnityEngine.Random.seed = 51;
            return (string)AccessTools.Method(typeof(GameOverWindow), "GenerateText").Invoke(new GameOverWindow(), null);
        }
        finally { UnityEngine.Random.seed = seed; }
    }

    int scoreUpdate;

    static void CheckTiedScores(string report)
    {
        Check(report.Contains("Curie") && report.IndexOf("Faraday") > report.IndexOf("Curie"),
            "Tied campaigns ranked differently");
    }

    void CheckDifficulty()
    {
        Check(Session != null, "Disconnected while sharing difficulty");
        if (!Session.AllReady || Session.Restoring || Session.ApplyingSnapshot || GameSync.Rebuilding ||
            Time.realtimeSinceStartup - started < 1.5f) return;
        if (!Resume)
        {
            if (World.IsLoaded || Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null ||
                MissionLog.Reading || GlobalSettings.FirstTimeIn) return;
            switch (step)
            {
                case 4:
                    if (!Together("before", DifficultyKey())) return;
                    CheckDifficultyMenu();
                    resetSeed = Session.Seed;
                    if (Host)
                    {
                        Ok(new DifficultyPreset {
                            Scrap = ChallengeLevel.Easy, UpgradeWear = ChallengeLevel.Hard,
                            Slime = SlimeDifficulty.Disabled, Radiation = false, Vents = false,
                            BlockingDrones = false, ObstaclesInStartRoom = true, ObstaclesInOtherRooms = false,
                            EasyFirstGalaxy = true, AirlockWarnings = true, ResetEnemies = true,
                            EnemyReticles = false, AbnormalRevisits = true
                        }.Apply());
                        GameSaveFile.Save("D_SFTRST", true);
                        GameSaveFile.Save("HARD", true);
                        GameSaveFile.Save("MSG_SUP_DISDRONEWARN", true);
                    }
                    Next();
                    break;
                case 5:
                    if (!Together("difficulty", DifficultyKey())) return;
                    if (!Host)
                    {
                        Check(!new DifficultyPreset().Apply().Succeeded && !Campaign.IncreaseThreat().Succeeded &&
                            !Derelicts.Configure(Maps.SelectedShip, quarantined: true).Succeeded,
                            "Guest modified campaign rules or the destination");
                    }
                    if (!Together("checked-rules")) return;
                    if (Host)
                    {
                        Ok(GameMenus.Pause());
                        PauseMenu.Instance.PerformFullReset();
                    }
                    Next();
                    break;
                case 6:
                    if (Session.LastReset != RunReset.NewRun || Session.Seed == resetSeed ||
                        !Together("reset-difficulty", DifficultyKey()) || !Together("reset-chart", ChartKey()) ||
                        !Together("reset-dock", SaveKey())) return;
                    if (Host)
                    {
                        LogManager.LogDataFile.SaveValue("superpredator", "stepC", 2);
                        GameSaveFile.Save("SP", "scn1", true);
                        GalaxySaveFile.Save(Maps.CurrentSystem.GroupKey, "SP", 2);
                        GalaxySaveFile.Save(Maps.SelectedShip.GroupKey, "AI", 3);
                        GalaxyProcessor.ObjectiveFile.SaveSetting("LOG_2", "VIEWED", "True");
                    }
                    Next();
                    break;
                case 7:
                    if (!Seen("browsed", index))
                    {
                        if (!ObjectiveManual.IsObjectiveStepActive("superpredator", "stepC") ||
                            GalaxySaveFile.Get(Maps.CurrentSystem.GroupKey, "SP", 0) != 2) return;
                        if (!Host)
                        {
                            Session.FollowHost = false;
                            Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                            Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                            Check(!GameSaveFile.Get("SP", "scn2", false), "Guest browsing advanced the objective");
                            Session.FollowHost = true;
                        }
                    }
                    if (!Together("browsed")) return;
                    if (Host)
                    {
                        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                        Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                        Check(GameSaveFile.Get("SP", "scn2", false), "Host scan did not count");
                    }
                    Next();
                    break;
                case 8:
                    if (!Together("reset-story", StoryKey()) || !Together("reset-scores", ScoreKey()) ||
                        !Together("reset-targets", DestinationKey())) return;
                    // The guest kept a newer record but missed the preceding
                    // reset. Receiving both scores leaves a different file order.
                    if (!Host) GameSaveFile.Save("STAT_3", "NAME", "Stale");
                    Next();
                    break;
                case 9:
                    if (!Together("score-history")) return;
                    if (Host)
                    {
                        GameSaveFile.Save("STAT_2", "NAME", "Faraday");
                        GameSaveFile.Save("STAT_2", "ST_CUR_DAYS", 7);
                        GameSaveFile.Save("STAT_3", "NAME", "Curie");
                        GameSaveFile.Save("STAT_3", "ST_CUR_DAYS", 7);
                    }
                    Next();
                    break;
                case 10:
                    if (GameSaveFile.Get("STAT_3", "NAME", "") != "Curie" ||
                        GameSaveFile.Get("STAT_2", "NAME", "") != "Faraday") return;
                    scoreUpdate = Session.FullUpdates;
                    if (!Host) Session.RequestResync();
                    Next();
                    break;
                case 11:
                    if (!Host && Session.FullUpdates <= scoreUpdate) return;
                    var report = ScoreKey();
                    CheckTiedScores(report);
                    if (!Together("tied-scoreboard", report)) return;
                    Log("Matched reset difficulty and galaxy " + DifficultyKey());
                    Finish("PASS");
                    break;
            }
            return;
        }
        switch (step)
        {
            case 4:
                if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null ||
                    !Together("reopened-rules", DifficultyKey()) || !Together("reopened-chart", ChartKey()) ||
                    !Together("reopened-scores", ScoreKey()) || !Together("reopened-targets", DestinationKey()) ||
                    !Together("reopened-story", StoryKey())) return;
                string prior = Path.Combine(Path.GetDirectoryName(sync), "difficulty");
                CheckTiedScores(ScoreKey());
                Check(DifficultyKey() == File.ReadAllText(Path.Combine(prior, "reset-difficulty-0")),
                    "Reopened different settings");
                Check(StoryKey() == File.ReadAllText(Path.Combine(prior, "reset-story-0")) &&
                    GameSaveFile.Get("SP", "scn2", false) &&
                    GalaxySaveFile.Get(Maps.CurrentSystem.GroupKey, "SP", 0) == 2 &&
                    GalaxySaveFile.Get(Maps.SelectedShip.GroupKey, "AI", 0) == 3, "Lost objective targets");
                if (Host)
                {
                    if (Maps.SelectedShip.IsQuarantined) Ok(Derelicts.Configure(Maps.SelectedShip, quarantined: false));
                    Ok(Boarding.Open());
                }
                Next();
                break;
            case 5:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Together("loadout")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 6:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Terminal.Available ||
                    !Together("difficulty-mission", World.Rooms.Length + "/" + World.Doors.Length + "/" + DifficultyKey()))
                    return;
                if (Host)
                {
                    Ok(new DifficultyPreset { Slime = SlimeDifficulty.Easy, Scrap = ChallengeLevel.Hard }.Apply());
                    GameSaveFile.Save("D_SFTRST", false);
                    GameSaveFile.Save("HARD", false);
                    GameSaveFile.Save("MSG_SUP_DISDRONEWARN", false);
                    GameSaveFile.Save("SP", "scn3", true);
                    GalaxyProcessor.ObjectiveFile.SaveSetting("LOG_3", "VIEWED", "True");
                }
                Next();
                break;
            case 7:
                if (!Together("changed-difficulty", DifficultyKey()) || !Together("changed-story", StoryKey())) return;
                if (simulateRelay && Host) Mark("change");
                Next();
                break;
            case 8:
                if (simulateRelay && Session.Generation != 2 || Session.Stage != Stage.Mission ||
                    !GlobalSettings.MissionStarted || !World.IsLoaded || !Terminal.Available) return;
                Check(DifficultyKey() == ReadMarker("changed-difficulty"), "Lost mission difficulty");
                Check(StoryKey() == ReadMarker("changed-story"), "Lost mission story flags");
                if (!Together("restored-difficulty", DifficultyKey()) ||
                    !Together("restored-targets", DestinationKey())) return;
                Log("Matched campaign and mission difficulty after reopening " + DifficultyKey());
                Finish("PASS");
                break;
        }
    }
}
