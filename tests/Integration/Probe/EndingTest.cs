using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static string finalReport, finalStatistics;
    static int finalDays;
    static bool nativeDefeat;
    bool soloStarted, soloMoveRejected;

    static void CheckSoloFleet(LocalPlayer player)
    {
        var inventory = player.Inventory;
        var before = FleetFrame.Capture(player);
        bool refused = false;
        using (var reader = new BinaryReader(new MemoryStream(before, false)))
        {
            var snapshot = FleetFrame.Read(reader);
            try { snapshot.Restore(player); }
            catch (InvalidOperationException) { refused = true; }
        }
        Check(refused && player.Inventory == inventory && Protocol.Matches(before, FleetFrame.Capture(player)),
            "Session restore touched a solo fleet");
    }
    string soloRoot;
    int originalSeed;

    static void PrepareSoloPump()
    {
        var board = new ShipBoard();
        board.Room("bay", 4, 4, 7, 7);
        board.Passage("start", "bay", BoardSide.Left, 2, start: true);
        board.Place("power", BoardKind.PowerInlet, "bay", 5, 5);
        board.Place("pump", BoardKind.FuelAccess, "bay", 6, 7);
        Ok(Boards.Apply(Maps.SelectedShip, board));
    }

    void StartSoloGather(DroneHandle worker)
    {
        var room = World.Rooms.Single(r => !r.IsBoardingVessel);
        Ok(room.Discover());
        Ok(room.SetExplored(true));
        var hatch = room.Doors.Single(d => d.IsAirlock);
        if (hatch.State == DoorState.Closed) Ok(hatch.Open());
        pump = room.ItemsOfType<FuelAccess>().Single();
        pump.Scanned();
        pump.countPropulsionFuel = 1;
        pump.countJumpFuel = 1;
        worker.Native.CurrentRoom = room.Native;
        worker.Native.MoveToPosition(Host ? room.Center + Vector3.right * 2 : pump.transform.position);
        scrapBefore = worker.Scrap;
        Ok(MissionControl.SetSpeed(2));
        Terminal.Output.Subscribe(probeMod, line => soloMoveRejected |= line.Text.Contains("gathering fuel - cannot move"));
        Ok(Terminal.Execute(Host ? "gather 1 all; navigate 1 r1" : "gather 1; navigate 1 r1"));
    }

    bool SoloGatherReturned()
    {
        Check(!soloMoveRejected, "Queued navigation ran during fuel collection");
        var worker = World.FindDrone(1);
        if (worker.IsPumpingFuel && !sawPump)
        {
            sawPump = true;
            // The pile becomes visible only after the gather command starts.
            Ok(Loot.Place(worker.Room, worker.Room.Center + Vector3.right, out firstPile));
        }
        if (worker.IsPumpingFuel) firstPile.Native.Scanned();
        if (!sawPump || worker.Room?.IsBoardingVessel != true) return false;
        Check(!worker.IsPumpingFuel && !worker.IsGathering && worker.PropulsionFuel == 1 && worker.JumpFuel == 1 &&
            worker.Scrap == scrapBefore + (Host ? 1 : 0), "Solo gather returned with incorrect cargo");
        Log("Solo gather finished and queued navigation returned drone 1 to the ship");
        return true;
    }

    // Continue the three-mission campaign through an actual fleet loss.
    // No call to InitiateGameOver or a synthetic campaign rule in the probe.
    void EndCampaign()
    {
        switch (step)
        {
            case 11:
                if (Maps.SelectedShip == null || !Session.AllReady || Travel.IsMoving) return;
                if (!Seen("last-route"))
                {
                    if (Host)
                    {
                        var next = Travel.Routes(false, true).Where(r => !r.Destination.HaveVisited &&
                            r.Destination.DungeonType != DungeonTypeEnum.Stargate &&
                            r.Destination.DungeonType != DungeonTypeEnum.AutoTrade).OrderBy(r => r.Days).First();
                        Mark("last-route", next.Destination.InternalId.ToString());
                        Ok(Maps.Select(next.Destination));
                        Ok(Travel.Visit(next.Destination));
                    }
                    return;
                }
                if (GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon.InternalId !=
                    int.Parse(ReadMarker("last-route")) || !Together("last-ship", SaveKey())) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 12:
                if (Session.Stage != Stage.Boarding || !Boarding.Preparing || !Session.AllReady ||
                    !Together("last-boarding")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 13:
                if (finalReport != null)
                {
                    Check(nativeDefeat && finalReport.Length > 30, "Native game over or statistics missing");
                    if (!Together("ended", finalDays + "/" + finalReport) ||
                        !Together("totals", finalStatistics)) return;
                    Log("Matched final statistics at day " + finalDays + " after four boarded ships");
                    Next();
                    return;
                }
                if (Seen("loss") || !World.IsLoaded || !GlobalSettings.MissionStarted ||
                    !Session.AllReady || MissionControl.IsPaused || frames < 100) return;
                if (!Together("last-briefing", MissionLog.Briefing)) return;
                if (Host)
                {
                    Mark("loss");
                    GameSaveFile.Save("D_SFTRST", false);
                    var room = World.Rooms.First(r => !r.IsBoardingVessel);
                    foreach (var d in World.Drones)
                    {
                        d.Native.MoveToPosition(room.Center);
                        d.Native.CurrentRoom = room.Native;
                        Ok(d.Disable());
                        d.Native.CanBeTowed = false;
                    }
                }
                break;
        }
    }

    void Offline()
    {
        Check(step == 14 || Session == null, "Session leaked into solo game");
        switch (step)
        {
            case 0:
                if (Controls.Focus != InputLayer.MainMenu || frames < 100) return;
                InstallHooks();
                step = 13;
                Next();
                break;
            case 14:
                if (Session != null || Controls.Focus != InputLayer.MainMenu || frames < 100) return;
                Check(!OnlineRun.Active && !NavigationGuard.Applying && !Authority.Replica &&
                    SessionProfile.Current == null && !Determinism.Seed.HasValue, "Online guard left active");
                Check(probeMod.Storage(SaveScope.Profile).Read("probe") == "offline", "Solo mod storage not restored");
                if (scenario == "ending")
                {
                    Check(GameSaveFile.Get("COOP_VERIFY_PROFILE", 0) == 7351, "Original profile missing");
                    Check(CampaignSlot.List().Length == 0, "Completed campaign advertised for resume");
                }
                soloRoot = GameFileHelper.GetBaseGameFileLocation();
                Check(Path.GetFullPath(soloRoot).TrimEnd(Path.DirectorySeparatorChar) ==
                    Path.GetFullPath(ModdedRun.ProfileDirectory).TrimEnd(Path.DirectorySeparatorChar), "Wrong solo profile");
                originalSeed = 32711 + index;
                Ok(Campaign.StartSeeded(originalSeed));
                Next();
                break;
            case 15:
                if (Maps.SelectedShip == null || MissionLog.Reading || frames < 120) return;
                Check(originalSeed == Campaign.UniverseSeed && !OnlineRun.Active, "Wrong solo universe");
                CheckSoloFleet(GlobalSettings.GameState.ThePlayer);
                GameSaveFile.Save("HNT_DISABLE", true);
                Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                if (scenario == "offline") PrepareSoloPump();
                Ok(Boarding.Open());
                Next();
                break;
            case 16:
                if (!Boarding.Preparing) return;
                new Harmony("test.coopplay.boarding").PatchAll(typeof(BoardingKeys));
                BoardingKeys.Press(KeyCode.Return);
                Check(BoardingConfigUi.Instance.ReadyToBoard && !BoardingConfigUi.Instance.IsVisible,
                    "Co-op intercepted solo boarding");
                Next();
                break;
            case 17:
                if (!World.IsLoaded || MissionLog.Reading || GlobalSettings.ShowingGameOverlayWindow ||
                    ConsoleWindow3.Instance == null || frames < 100) return;
                if (!GlobalSettings.MissionStarted && !soloStarted)
                {
                    Ok(MissionControl.Start(true));
                    soloStarted = true;
                    return;
                }
                if (!GlobalSettings.MissionStarted || !Terminal.Available) return;
                Check(MissionLog.Briefing == null && !Authority.Replica, "Co-op story captured offline");
                if (scenario == "offline")
                {
                    var lines = File.ReadAllLines(GameFileHelper.AliasFullPath());
                    Check(lines.Contains("ga=navigate 1 $r; gather all") && lines.Contains("begin=status") &&
                        lines.Count(line => line.StartsWith("begin=")) == 1 &&
                        Aliases.Player.Count(a => a.CommandName == "vanillaplayer" + index) == 1,
                        "Offline file or command cache missing imported aliases");
                    int uses = Terminal.Uses("status");
                    Ok(Terminal.Execute("checkstatus"));
                    Check(Terminal.Uses("status") > uses, "Imported shortcut failed offline");
                }
                Focus(1);
                Check(Terminal.Execute("stop 1").Status != ActionStatus.Cancelled, "Co-op intercepted a solo order");
                var drone = World.FindDrone(1);
                float health = drone.Health;
                Ok(drone.Damage(5));
                Check(drone.Health < health, "Damage cancelled offline");
                Ok(MissionControl.Pause());
                Ok(MissionControl.Resume());
                if (scenario == "offline") StartSoloGather(drone);
                Next();
                break;
            case 18:
                if (MissionControl.IsPaused || frames < 80) return;
                if (scenario == "offline" && !SoloGatherReturned()) return;
                var action = MissionControl.Extract();
                if (!action.Succeeded && !Dialogs.Visible) action = MissionControl.Extract();
                Check(DungeonManager.Instance.IsExiting, "Solo extraction blocked " + action.Reason);
                Next();
                break;
            case 19:
                if (World.IsLoaded || Maps.SelectedShip == null || frames < 120) return;
                Check(MissionControl.Last?.Outcome == MissionOutcome.Extracted && Campaign.UniverseSeed == originalSeed &&
                    soloRoot == GameFileHelper.GetBaseGameFileLocation() && !OnlineRun.Active, "Solo progression");
                Log("Independent solo mission " + originalSeed + " and normal profile");
                Finish("PASS");
                break;
        }
    }
}
