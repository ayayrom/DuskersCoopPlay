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
    int trip = 1;
    int priorScrap, priorFuel, oldShip;
    string capturedReport;
    bool SyncTrip(string tag, string state = "") => Together(tag + trip, state);

    static string FlightLogKey() => string.Join("|", Fleet.History().Select(row =>
        row.Kind + "/" + row.Day + "/" + row.DaysTraveled + "/" + row.SystemId + "/" + row.SystemName + "/" +
        row.ShipId + "/" + row.ShipName + "/" + row.MissionSeconds.ToString("R") + "/" + row.Outcome + "/" +
        row.ScrapCollected + "/" + string.Join(",", Array.ConvertAll(row.DroneIds, id => id.ToString()))).ToArray());

    static string FlightKey()
    {
        var log = Fleet.History();
        var last = MissionControl.Last;
        Check(last != null && last.CampaignId == Campaign.Id &&
            log.Count(row => row.MissionId == last.MissionId && row.Outcome == last.Outcome) == 1,
            "Debrief missing from this campaign's flight history");
        return FlightLogKey() + "/" + last.ShipName + "/" + last.Scene + "/" + last.Reason + "/" +
            last.ShipId + "/" + last.Seconds.ToString("R") + "/" + last.Outcome + "/" + last.ScrapCollected + "/" +
            last.PropulsionCollected + "/" + last.JumpCollected + "/" + last.CargoChange + "/" +
            string.Join(",", Enum.GetValues(typeof(Supply)).Cast<Supply>().Select(s => last.Change(s).ToString()).ToArray()) +
            "/" + string.Join(",", Array.ConvertAll(last.StrandedDroneIds, id => id.ToString())) +
            "/" + string.Join(",", last.AbandonedEquipment) + "/" + string.Join(",", last.Changes);
    }

    // Read the native counters independently of the journal's list. An
    // implicit zero and an explicitly reset zero have the same meaning.
    static string StatisticsKey()
    {
        var settings = Traverse.Create(GameSaveFile.Instance).Field("_settings").GetValue<IDictionary<string, string>>();
        return string.Join("/", settings.Where(s => s.Key.StartsWith("ST_", StringComparison.Ordinal) && s.Value != "0")
            .OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + s.Value).ToArray());
    }

    bool CompanionClip(string key, AudioSource[] clips, Action play, float volume)
    {
        if (!Seen(key + "-ready", index))
        {
            Check(clips != null && clips.Length != 0, "No clips for " + key);
            foreach (var source in clips) source.Stop();
            if (!Host)
            {
                play();
                Check(!clips.Any(c => c.isPlaying), "Independent companion cue " + key);
            }
        }
        if (!Together(key + "-ready")) return false;
        if (Host && !Seen(key + "-sent"))
        {
            play();
            Mark(key + "-sent");
        }
        if (!Seen(key, index))
        {
            var active = Array.FindIndex(clips, c => c.isPlaying);
            if (active < 0) return false;
            Check(Mathf.Approximately(clips[active].volume, volume), "Wrong volume for " + key);
            Mark(key, active + "/" + clips[active].clip.name);
            Log(key + " " + ReadMarker(key, index));
        }
        return Together(key, ReadMarker(key, index));
    }

    bool CompanionTrip(Drone carrier)
    {
        var companion = Array.Find(Enemies.All, e => e.Kind == EnemyKind.Companion);
        if (companion?.Brain == null) return false;
        var friend = (DronesBestFriend)companion.Native;
        if (Host && !Seen("companion-action" + trip))
        {
            if (trip == 1) Ok(companion.Rescue());
            else friend.TakeDamage(10000, DamageType.Physical, carrier);
            Mark("companion-action" + trip);
        }
        if (trip == 1 ? !GameplayManager.CheckForDronesBestFriendInDroneBay() : !friend.IsDead) return false;
        return SyncTrip("companion-state", companion.IsBoarding + "/" + friend.IsDead);
    }

    static string DerelictKey(DungeonInfo ship, bool boarded)
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            FleetFrame.WriteDerelict(writer, ship);
            if (boarded)
                foreach (BaseShipUpgrade gear in ship.InstalledInventory.Items)
                {
                    var module = DungeonManager.Instance.ShipUpgrades.Find(m => m != null && m.ThisUpgrade?.Id == gear.Id);
                    if (module != null) Check(module.ThisUpgrade == gear, "Derelict module detached from inventory");
                }
            return Convert.ToBase64String(stream.ToArray());
        }
    }

    static string SavedModules()
    {
        var records = new List<string>();
        // After a restart the native slot list can be empty even though
        // the galaxy save still references equipment from earlier missions.
        foreach (var mount in GalaxySaveFile.GetAllGroups("SLOT_"))
        {
            string item = GalaxySaveFile.Get(mount, "SLOT_INSTKEY", "");
            if (string.IsNullOrEmpty(item)) continue;
            string owner = GalaxySaveFile.Get(mount, "P", "");
            string type = UniverseSaveFile.Get(item, "TYPE", "");
            Check(!string.IsNullOrEmpty(type) && UniverseSaveFile.Get(item, "P", "") == owner,
                "Missing derelict equipment record " + owner + "/" + item);
            records.Add(owner + ":" + mount + "/" + GalaxySaveFile.Get(mount, "SLOTNUM", -1) +
                "/" + GalaxySaveFile.Get(mount, "STATE", 0) + "/" + GalaxySaveFile.Get(mount, "MCOUNT", 0) +
                "/" + GalaxySaveFile.Get(mount, "BREAK_PROB", 0f).ToString("F3") +
                "/" + item + "/" + type + "/" + UniverseSaveFile.Get(item, "SLOT", -1) +
                "/" + UniverseSaveFile.Get(item, "STATE", "") + "/" + UniverseSaveFile.Get(item, "INV_MISSIONS", 0) +
                "/" + UniverseSaveFile.Get(item, "INV_BREAK_PROB", 0f).ToString("F3"));
        }
        records.Sort(StringComparer.Ordinal);
        return string.Join(",", records.ToArray());
    }

    readonly HashSet<int> searched = new HashSet<int>();
    readonly HashSet<int> exhausted = new HashSet<int>();
    StarSystemInfo outbound;
    int departingGalaxy;

    // A small galaxy can contain fewer than ten unvisited, boardable derelicts.
    // Fly to a gate using the same navigation and travel costs as the first crossing.
    void LeaveGalaxy()
    {
        if (Maps.Galaxy.InternalID != departingGalaxy)
        {
            outbound = null;
            searched.Clear();
            return;
        }
        if (Maps.View == GalaxyMapState.StarSystems)
        {
            if (Maps.CurrentSystem.InternalId == outbound.InternalId) Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            else Ok(Travel.Jump(outbound));
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || Maps.Locations.Length == 0) return;
        var gate = Maps.Locations.First(d => d.DungeonType == DungeonTypeEnum.Stargate);
        if (GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon != gate) Ok(Travel.Visit(gate));
        else Ok(Travel.RequestGate());
    }

    // Exercise normal procedural ships after leaving the starting galaxy.
    // Keep the game's original generation settings and travel costs.
    bool AtDerelict()
    {
        string key = "destination" + trip;
        if (Travel.IsMoving || !Session.AllReady || Maps.CurrentSystem == null || Maps.Galaxy == null ||
            Maps.Universe.IsJumpingToGalaxy) return false;
        if (Maps.Universe.IsInTravelMode)
        {
            if (Maps.View == GalaxyMapState.Universe && Together("crossing" + Maps.Galaxy.InternalID) && Host)
            {
                Log("Continuing expedition through gate after " + (trip - 1) + " derelicts");
                GalaxyMapManager.Instance.ExternalConfirmJump();
                Maps.Universe.BeginJumpToGalaxy(Maps.CurrentSystem);
                Maps.Universe.EndTravelMode();
            }
            return false;
        }
        if (Seen(key)) return Maps.SelectedShip?.InternalId == int.Parse(ReadMarker(key));
        if (!Host) return false;
        if (outbound != null) { LeaveGalaxy(); return false; }
        if (Maps.View == GalaxyMapState.StarSystems)
        {
            if (!searched.Contains(Maps.CurrentSystem.InternalId)) Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            else
            {
                var routes = Travel.Routes(true, true).OrderBy(r => r.Days).ToArray();
                var next = routes.FirstOrDefault(r => !searched.Contains(r.System.InternalId) && !r.System.IsNursery);
                if (next != null) Ok(Travel.Jump(next.System));
                else
                {
                    departingGalaxy = Maps.Galaxy.InternalID;
                    exhausted.Add(departingGalaxy);
                    outbound = new[] { Maps.CurrentSystem }.Concat(routes.Select(r => r.System))
                        .FirstOrDefault(s => Maps.GateDestination(s) is UniverseNode other && !exhausted.Contains(other.InternalID));
                    Check(outbound != null, "No reachable system or unexplored gate for derelict " + trip);
                }
            }
            return false;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip == null || Maps.Locations.Length == 0) return false;
        var target = Travel.Routes(false, true).Where(r => !r.Destination.IsDesignedShip &&
            r.Destination.DungeonType == DungeonTypeEnum.Derelict &&
            Derelicts.Inspect(r.Destination) is ShipReport report && !report.Visited && report.HasEquipment)
            .OrderByDescending(r => r.Destination.InfestationTypeCountValue).ThenBy(r => r.Days).FirstOrDefault();
        if (target == null)
        {
            searched.Add(Maps.CurrentSystem.InternalId);
            Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
        }
        else
        {
            Mark(key, target.Destination.InternalId.ToString());
            Ok(Maps.Select(target.Destination));
            Ok(Travel.Visit(target.Destination));
        }
        return false;
    }

    void CampaignTest()
    {
        Check(Session != null, "Disconnected during campaign");
        if (Departure.Summary != null) capturedReport = Departure.Summary;
        var player = GlobalSettings.GameState?.ThePlayer;
        switch (step)
        {
            case 4:
                if (!Together("start")) return;
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Reserve, scenario == "expedition" ? 100 : 30));
                    Member(2).DroneName = "Wayfarer";
                }
                Next();
                break;
            case 5:
                if (scenario == "expedition" && !AtDerelict()) return;
                if (Travel.IsMoving || !Session.AllReady || Maps.SelectedShip == null ||
                    Member(2)?.DroneName != "Wayfarer" || Cargo.Get(Supply.Reserve) < 1 ||
                    Maps.SelectedShip != player.CurrentDockedDungeon || Maps.SelectedShip.InternalId == oldShip) return;
                if (!SyncTrip("before", SaveKey())) return;
                oldShip = Maps.SelectedShip.InternalId;
                priorScrap = Cargo.Get(Supply.Scrap);
                priorFuel = Cargo.Get(Supply.Jump);
                capturedReport = null;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 6:
                if (Session.Stage != Stage.Boarding || !Boarding.Preparing || !Session.AllReady ||
                    !SyncTrip("boarding")) return;
                if (Host) Ok(Boarding.Ready(true));
                Next();
                break;
            case 7:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || frames < 100 ||
                    MissionControl.IsPaused || Controls.Focus != InputLayer.Mission) return;
                if (!Host) Check(!MissionControl.Extract().Succeeded, "Guest extraction");
                Check(!string.IsNullOrEmpty(MissionLog.Briefing), "Ship log missing");
                if (!SyncTrip("derelict", DerelictKey(player.CurrentDockedDungeon, true))) return;
                if (!SyncTrip("mission", World.Rooms.Length + "/" + World.Doors.Length + "/" + MissionLog.Briefing)) return;
                if (scenario == "campaign" && trip == 2)
                {
                    var ship = BoardingShip.Instance;
                    if (!CompanionClip("ship-bark", ship.OwnedDbfBarkAudio, ship.PlayOwnedDbfBarkSound, GameAudio.AlertVolume) ||
                        !CompanionClip("ship-whine", ship.OwnedDbfWhineAudio, ship.PlayOwnedDbfWhineSound, GameAudio.AlertVolume) ||
                        !CompanionClip("ship-idle", ship.OwnedDbfNonBarkAudio, ship.PlayOwnedDbfNonBarkSound, GameAudio.AlertVolume)) return;
                }
                if (scenario == "expedition")
                {
                    Check(!player.CurrentDockedDungeon.IsDesignedShip && !player.CurrentStarSystem.IsNursery,
                        "Expected a normal generated derelict");
                    var nursery = UniverseSaveFile.GetAllGroups("OBJN_", "P", "SYS_NURSERY")
                        .Select(key => UniverseSaveFile.Get(key, "EPIDX", -1)).OrderBy(n => n).ToArray();
                    // Only legacy campaigns start in the scripted nursery.
                    // A procedural run must never save regular ships there.
                    Check((nursery.Length > 0) == Session.ScriptedOpening &&
                        nursery.SequenceEqual(Enumerable.Range(0, nursery.Length)),
                        "Invalid starting ship order after travelling");
                    Log("Boarded " + Session.Ship + " with " + World.Rooms.Length + " rooms, " +
                        World.Doors.Length + " doors, " + Enemies.All.Length + " enemies");
                }
                if (Host)
                {
                    var drone = World.FindDrone(1);
                    if (scenario == "campaign" && trip <= 2)
                    {
                        Ok(Enemies.Spawn(EnemyKind.Companion, World.Rooms.First(r => !r.IsBoardingVessel), out _));
                        UniverseSaveFile.Save("DBF_SPAWN", trip);
                    }
                    Ok(Loot.Place(drone.Room, drone.Position, out var drop));
                    Ok(drone.Room.SetExplored(true));
                    Ok(drone.Gather(drop));
                    ((GathererUpgrade)drone.Upgrade(DroneUpgradeType.Gatherer)).jumpFuel = 1;
                    Ok(World.FindDrone(2).Damage(3));
                    if (trip == 2)
                    {
                        var victim = World.FindDrone(3).Native;
                        var room = World.Rooms.First(r => !r.Native.boardingVessel);
                        victim.MoveToPosition(room.Center);
                        victim.CurrentRoom = room.Native;
                        Ok(World.FindDrone(3).Disable());
                    }
                }
                Next();
                break;
            case 8:
                var carrier = World.FindDrone(1);
                if (carrier.Scrap != 1 || carrier.JumpFuel != 1 || trip == 2 && !World.FindDrone(3).Native.IsDead ||
                    Time.realtimeSinceStartup - started < 0.45f) return;
                if (scenario == "campaign" && trip <= 2 && !CompanionTrip(carrier.Native)) return;
                if (!SyncTrip("recovered", World.FindDrone(2).Health.ToString())) return;
                if (Host)
                {
                    var action = MissionControl.Extract();
                    if (!action.Succeeded && !Dialogs.Visible) action = MissionControl.Extract();
                    if (Dialogs.Visible && trip == 2)
                        AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                            .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                    Check(DungeonManager.Instance.IsExiting, "Host exit failed " + action.Reason);
                }
                Next();
                break;
            case 9:
                if (World.IsLoaded || !Session.AllReady || Session.Stage != Stage.Map ||
                    Maps.SelectedShip == null || frames < 100) return;
                var summary = MissionControl.Last;
                Check(summary != null && summary.Outcome == MissionOutcome.Extracted, "No results");
                Check(capturedReport != null && capturedReport.Length > 30, "Missing native report");
                Check(Cargo.Get(Supply.Scrap) == priorScrap + 1 && Cargo.Get(Supply.Jump) == priorFuel + 1,
                    "Incorrect delivery " + Balances());
                Check(Fleet.Members.Length == (trip < 2 ? 3 : 2), "Casualty count " + Fleet.Members.Length);
                Check(summary.ScrapCollected == 1 && summary.JumpCollected == 1, "Collection results");
                if (!SyncTrip("mission-time", summary.Seconds.ToString("R") + "/" + GlobalSettings.MissionTime.ToString("R")) ||
                    !SyncTrip("flights", FlightKey()))
                    return;
                if (!SyncTrip("returned", DerelictKey(player.CurrentDockedDungeon, false)) ||
                    !SyncTrip("saved-modules", SavedModules()) ||
                    !SyncTrip("statistics", StatisticsKey())) return;
                if (scenario == "campaign")
                {
                    Check(GlobalSettings.OwnsDronesBestFriend && UniverseSaveFile.Get("DBF_HOME", 0) == 1 &&
                        UniverseSaveFile.Get("DBF_DIED", 0) == (trip == 1 ? 0 : 1) &&
                        UniverseSaveFile.Get("STAT_VDUN", 0) == trip, "Companion or visit history");
                    var map = GalaxyMapManager.Instance;
                    if (trip == 1 && !CompanionClip("map-idle", map.OwnedDbfSounds, map.PlayDbfNonBark, GameAudio.AmbienceVolume)) return;
                }
                if (!SyncTrip("after", capturedReport + "/" + string.Join(",", summary.Changes) + "/" +
                    string.Join(",", summary.StrandedDroneIds.Select(id => id.ToString()).ToArray()) + "/" + SaveKey())) return;
                Log("Matched mission " + trip + " report, survivors " + Fleet.Members.Length + ", " + Balances());
                Next();
                break;
            case 10:
                if (scenario == "ending" && trip == 3)
                {
                    Next();
                    return;
                }
                if (trip == (Environment.GetEnvironmentVariable("COOP_TEN") == "1" ? 10 : 3))
                {
                    if (Together("finish")) Finish("PASS");
                    return;
                }
                if (Host && scenario != "expedition")
                {
                    var target = Travel.Routes(false, true).Where(x => !x.Destination.HaveVisited)
                        .OrderBy(x => x.Days).First().Destination;
                    Ok(Maps.Select(target));
                    Ok(Travel.Visit(target));
                }
                trip++;
                step = 4;
                Next();
                break;
        }
    }
}
