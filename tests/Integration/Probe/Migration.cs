using System;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    // Ordered local test mailboxes substitute for the SDK only. Exercise
    // RelayTransport, the game protocol, profile switching and native scenes.
    sealed class TestRelay : IRelay, ILobbyMembers
    {
        readonly Probe probe;
        readonly BinaryReader[] incoming = new BinaryReader[PilotTable.Slots];
        readonly BinaryWriter[] outgoing = new BinaryWriter[PilotTable.Slots];
        bool disconnected;
        public TestRelay(Probe probe) { this.probe = probe; }
        public IntPtr Local => new IntPtr(probe.index + 1);
        public IntPtr Owner { get; private set; }
        public bool Present(string identity) => identity != "test-1" || !probe.MapLoss && probe.scenario != "loss" || !probe.Seen("change");
        bool restarted;
        public string Member(IntPtr peer) => "test-" + peer;
        public bool Tick()
        {
            if (!restarted && probe.scenario == "restart" && probe.Seen("fresh"))
            {
                CloseStreams();
                restarted = true;
            }
            Owner = new IntPtr(probe.Seen("extract-owner") ? 1 : probe.Seen("combat-owner") ? 2 :
                probe.Seen("board-owner") ? 1 : probe.Seen("change") ? 2 : 1);
            return true;
        }

        // One writer per direction. Creating and renaming a file for every
        // fragment can stall the four-player host inside relay polling.
        FileStream Open(int from, int to)
        {
            var path = Path.Combine(probe.sync, (restarted ? "fresh-" : "frame-") + from + "-" + to);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        }

        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            int to = peer.ToInt32() - 1;
            if (outgoing[to] == null) outgoing[to] = new BinaryWriter(Open(probe.index, to));
            var writer = outgoing[to];
            writer.Write(length);
            writer.Write(packet, 0, length);
            writer.Flush();
            return true;
        }

        // EosProcess delivers an empty helper message as a disconnect on
        // each endpoint. Release the operator even if reconnect is delayed.
        internal void Disconnect()
        {
            Send(Owner, new byte[0], 0);
            disconnected = true;
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            if (disconnected)
            {
                disconnected = false;
                peer = Owner;
                return -1;
            }
            peer = IntPtr.Zero;
            for (int from = 0; from < probe.count; from++)
            {
                if (from == probe.index) continue;
                if (incoming[from] == null) incoming[from] = new BinaryReader(Open(from, probe.index));
                var reader = incoming[from];
                var stream = reader.BaseStream;
                long available = stream.Length - stream.Position;
                if (available < sizeof(int)) continue;
                int length = reader.ReadInt32();
                if (length < 0 || length > packet.Length) throw new InvalidDataException("Invalid test packet size");
                if (available - sizeof(int) < length)
                {
                    stream.Position -= sizeof(int);
                    continue;
                }
                peer = new IntPtr(from + 1);
                if (length == 0) return -1;
                for (int read = 0; read < length;)
                {
                    int part = reader.Read(packet, read, length - read);
                    if (part == 0) throw new EndOfStreamException();
                    read += part;
                }
                return length;
            }
            return 0;
        }

        public void Close(IntPtr peer) { }
        public void Dispose()
        {
            // Leaving the EOS lobby notifies the remaining members. Without
            // this the host would wait forever for a reader that has already
            // returned to the main menu after the final report.
            try
            {
                foreach (var writer in outgoing)
                    if (writer != null) writer.Write(0);
            }
            finally { CloseStreams(); }
        }

        void CloseStreams()
        {
            foreach (var reader in incoming) reader?.Close();
            foreach (var writer in outgoing) writer?.Close();
            Array.Clear(incoming, 0, incoming.Length);
            Array.Clear(outgoing, 0, outgoing.Length);
        }
    }

    [HarmonyPatch(typeof(CoopPlay.Plugin), "CreateRelay")]
    static class SimulatedLobby
    {
        internal static Probe current;
        internal static TestRelay Connection;
        internal static string Code;
        static bool Prefix(bool hosting, string lobbyCode, ref IRelay __result)
        {
            Check(hosting == current.Host && JoinCode.Parse(lobbyCode) == lobbyCode && lobbyCode != null,
                "Invalid private lobby request");
            if (!hosting) Check(lobbyCode == current.ReadMarker("code"), "Joined the wrong lobby");
            Code = lobbyCode;
            __result = Connection = new TestRelay(current);
            return false;
        }
    }

    bool MapLoss => scenario == "travel-loss" || scenario == "save-loss";

    [HarmonyPatch(typeof(RetryableFileWriter), "WriteAllText")]
    static class SaveLoss
    {
        internal static bool armed;
        static void Prefix(string __0)
        {
            if (!armed || !__0.StartsWith(GameFileHelper.GetBaseGameFileLocation(), StringComparison.OrdinalIgnoreCase))
                return;
            armed = false;
            Log("At native save write boundary");
            SimulatedLobby.current.Mark("terminate");
            System.Threading.Thread.Sleep(5000);
            throw new Exception("Runner did not interrupt save");
        }
    }

    void InterruptMap()
    {
        if (Session == null || !Session.AllReady || Maps.SelectedShip == null) return;
        if (step == 4)
        {
            if (Session.RestoreFrame == null || !Together("before-interruption", SaveKey())) return;
            original = SaveKey();
            Next();
            return;
        }
        if (Host)
        {
            if (Seen("terminate")) return;
            if (scenario == "save-loss")
            {
                SaveLoss.armed = true;
                GlobalSettings.GameState.ThePlayer.MyShip.Name = "Uncommitted";
                UniverseSaveFile.Save("COOP_TEST", true);
                return;
            }
            GameSaveFile.Save("MSG_DJ", true);
            GameSaveFile.Save("HNT_DISABLE", true);
            var ship = Travel.Routes(false, true).OrderBy(x => x.Days).First().Destination;
            Ok(Maps.Select(ship));
            Ok(Travel.Visit(ship));
            Check(Travel.IsMoving, "No active trip to interrupt");
            Mark("terminate");
            return;
        }
        if (Session.Generation != 2 || Session.Count != count - 1 || Travel.IsMoving) return;
        Check(Session.Hosting == (index == 1), "Incorrect map owner");
        Check(SaveKey() == original, "Changed map state " + SaveKey() + " vs " + original);
        Mark("map-loss-verified");
        for (int i = 1; i < count; i++) if (!Seen("map-loss-verified", i)) return;
        Log("Recovered exact pre-interruption fleet and balances");
        Finish("PASS");
    }

    static string ActiveViews() => string.Join("|", DroneManager.Instance.dronesList
        .Where(d => d != null).OrderBy(d => d.DroneNumber).Select(d => d.InternalID + "/" +
            d.DVPName + "/" + d.DVPSeed + "/" + d.DVP?.dvpName + "/" + d.DVP?.seed).ToArray());

    static string ExitVideoClocks()
    {
        var ship = GlobalSettings.GameState.ThePlayer.MyShip;
        return ship.TimeInMission.ToString("R") + "/" + ship.TimeOfNextVideoLoss.ToString("R") + "/" +
            ship.TimeOfNextWarningVideoLoss.ToString("R") + "/" + ship.TimeOfNextVideoRestore.ToString("R") + "|" +
            string.Join("|", DroneManager.Instance.dronesList.Where(d => d != null).OrderBy(d => d.DroneNumber)
                .Select(d => d.InternalID + "/" + d.TimeInMission.ToString("R") + "/" +
                    d.TimeOfNextVideoLoss.ToString("R") + "/" + d.TimeOfNextVideoRestore.ToString("R")).ToArray());
    }

    // A generation barrier uses the original process index only as test
    // coordinator. All campaign actions below run on the current owner.
    void Transfers()
    {
        if (Session == null || Session.Count != count || !Session.AllReady && step != 10 && step != 11 || Session.Restoring) return;
        int generation = Session.Generation;
        if (generation > 1)
            Check(Session.Hosting == (index == (generation - 1) % 2), "Multiple or incorrect hosts");
        string state = Campaign.UniverseSeed + "/" + Session.Ship;
        switch (step)
        {
            case 4:
                if (Session.RestoreFrame == null || !Together("stable", state)) return;
                if (!Seen("before-map-transfer", index))
                {
                    ChoosePreview(GlobalSettings.GameState.ThePlayer);
                    if (index == 1)
                    {
                        Session.FollowHost = false;
                        OpenSystem(true);
                    }
                }
                if (!Together("before-map-transfer", preview.InternalId + "/" + firstNumber)) return;
                original = state;
                if (Host) Mark("change");
                Next();
                break;
            case 5:
                if (generation != 2 || Session.Stage != Stage.Map || Maps.SelectedShip == null ||
                    !Together("map-restored", state)) return;
                Check(state == original, "Map recovery changed dock");
                var prior = Maps.Systems.Single(s => s.InternalId == preview.InternalId);
                Check(prior.Dungeons == null && GalaxySaveFile.Get(prior.GroupKey, "FIRST_SHIP_ID", 0) == 0 &&
                    UniverseSaveFile.Get("LAST_SHIP_ID", 0) == firstNumber, "Host transfer retained a private preview");
                if (!Together("restored-preview", RouteKey())) return;
                if (Session.Hosting) Ok(Boarding.Open());
                Next();
                break;
            case 6:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Together("board-first", state)) return;
                if (Host) Mark("board-owner");
                Next();
                break;
            case 7:
                if (generation != 3 || !Boarding.Preparing || !Together("board-restored", state)) return;
                Check(state == original, "Boarding recovery changed dock");
                if (Session.Hosting) Ok(Boarding.Ready(true));
                Next();
                break;
            case 8:
                if (!GlobalSettings.MissionStarted || !World.IsLoaded || !Together("flight", state)) return;
                if (!Together("flight-views", ActiveViews())) return;
                if (Host) Mark("combat-owner");
                Next();
                break;
            case 9:
                if (generation != 4 || !GlobalSettings.MissionStarted || !World.IsLoaded ||
                    !Together("combat-restored", state)) return;
                Check(state == original, "Mission recovery changed dock");
                Check(ActiveViews() == ReadMarker("flight-views"), "Active drone camera changed on host transfer");
                if (Session.Hosting)
                {
                    if (Session.Synchronizing || MissionControl.IsPaused || BoardingShip.Instance.IsRedockingShip) return;
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    // An exit can be the only frame carrying the last change.
                    var ship = GlobalSettings.GameState.ThePlayer.MyShip;
                    ship.TimeOfNextVideoLoss = ship.TimeInMission + 1718;
                    ship.TimeOfNextWarningVideoLoss = ship.TimeOfNextVideoLoss - 10;
                    ship.TimeOfNextVideoRestore = ship.TimeOfNextVideoLoss + 15;
                    FleetFrame.SchematicFailed(ship, true);
                    var result = MissionControl.Extract();
                    if (!result.Succeeded && !Dialogs.Visible) result = MissionControl.Extract();
                    Check(DungeonManager.Instance.IsExiting, "Extraction failed " + result.Reason);
                    Mark("leaving-ship", DockedGearKey());
                    Mark("leaving-clocks", ExitVideoClocks());
                }
                Next();
                break;
            case 10:
                if (!AllObserved("extract-first", Session.Stage == Stage.Exiting)) return;
                if (Host) Mark("extract-owner");
                Next();
                break;
            case 11:
                if (generation != 5 || Session.Stage != Stage.Exiting || !World.IsLoaded ||
                    !DungeonManager.Instance.IsExiting || Departure.Summary == null ||
                    !Together("extract-restored", state + "/" + Departure.Summary)) return;
                Check(state == original, "Extraction recovery changed dock");
                Check(DockedGearKey() == ReadMarker("leaving-ship", 1), "Changed derelict during extraction recovery");
                Check(ActiveViews() == ReadMarker("flight-views"), "Active drone camera changed during extraction");
                var restored = GlobalSettings.GameState.ThePlayer.MyShip;
                Check(FleetFrame.SchematicFailed(restored) &&
                    Mathf.Abs(restored.TimeOfNextVideoLoss - restored.TimeInMission - 1718) < 0.25f &&
                    Mathf.Abs(restored.TimeOfNextVideoRestore - restored.TimeOfNextVideoLoss - 15) < 0.25f,
                    "Lost schematic repair or schedule during extraction");
                Check(ExitVideoClocks() == ReadMarker("leaving-clocks", 1),
                    "Video clocks changed during extraction " + ExitVideoClocks());
                Log("Map, boarding, mission and extraction ownership changes completed");
                Finish("PASS");
                break;
        }
    }

    string transferWeapon;
    HazardTimer transferTimer;
    int transferredHits;

    void InstallTransferChecks()
    {
        transferWeapon = probeMod.ContentIdFor("transfer");
        Combat.Weapons.Register(probeMod, "transfer", new WeaponSpec(3, 50, 1, 20));
        Combat.Ended.Subscribe(probeMod, shot =>
        {
            if (shot.WeaponId == transferWeapon && shot.Result == ShotResult.Hit) transferredHits++;
        });
        // A different initial delay on the replacement machine proves the host's
        // remaining time was restored when the local schedule was recreated.
        Api.MissionLoaded.Subscribe(probeMod, _ =>
            transferTimer = Hazards.Schedule(probeMod, "transfer", timer => { }, Host ? 120 : 240));
    }

    Shot TransferShot() => Combat.InFlight.Select(flight => Combat.TrackedShot(flight.Projectile))
        .FirstOrDefault(shot => shot?.WeaponId == transferWeapon);

    string original;

    EnemyHandle TransferPatrol()
    {
        int id = int.Parse(ReadMarker("hunter"));
        return Array.Find(Enemies.All, e => e.Key.Number == id && e.Kind == EnemyKind.PatrolBot);
    }

    static bool CompanionReady()
    {
        var item = Array.Find(Enemies.All, e => e.Kind == EnemyKind.Companion);
        if (!(item?.Native is DronesBestFriend friend) || !friend.IsWagging) return false;
        var skipped = (System.Collections.IDictionary)AccessTools.Field(typeof(DronesBestFriend), "_ignoreTargetMemory")
            .GetValue(friend);
        var drone = World.FindDrone(3).Native;
        return skipped.Contains(drone) && (float)skipped[drone] == 17 &&
            (float)AccessTools.Field(typeof(DronesBestFriend), "_wagTimer").GetValue(friend) == 9 &&
            UniverseSaveFile.Get("DBF_SPAWN", 0) == 1;
    }

    void Migration()
    {
        if (step == 7)
        {
            original = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
            if (!Together("initial", original)) return;
            if (scenario == "loss")
            {
                var drone = World.FindDrone(1);
                if (!Seen("before-hit", index)) initialHealth = drone.Health;
                if (!Together("before-hit", initialHealth.ToString())) return;
                if (Host)
                {
                    var room = Array.Find(World.Rooms, r => !r.IsBoardingVessel);
                    Ok(Enemies.Spawn(EnemyKind.PatrolBot, room, out patrol));
                }
            }
            else if (scenario == "migration")
            {
                if (Host && Session.Pilots.Owner(2) < 0) Focus(2);
                if (Session.Pilots.Owner(2) != 0) return;
                if (index == 1 && Session.Pilots.Position(2, 1) == 0)
                {
                    Focus(2);
                    buttons = 8;
                }
                if (Session.Pilots.Position(2, 1) != 1 || !Together("pilot-queue")) return;
                buttons = 0;
                var courier = World.FindDrone(1);
                if (!Seen("watch-command", index))
                {
                    ListenForResults();
                    Mark("watch-command");
                }
                if (Host && !Seen("ordered"))
                {
                    // Hold the first waypoint long enough to observe it on every client.
                    Ok(MissionControl.SetSpeed(0.05f));
                    Fit(3, DroneUpgradeType.StealthField);
                    ((StealthUpgrade)World.FindDrone(3).Upgrade(DroneUpgradeType.StealthField)).OverridePower(50);
                    var home = courier.Room;
                    var next = Array.Find(World.Rooms, r => !r.IsBoardingVessel);
                    Ok(Enemies.Spawn(EnemyKind.Companion, next, out _));
                    Ok(Enemies.Spawn(EnemyKind.PatrolBot, World.Rooms.Last(r => !r.IsBoardingVessel), out patrol));
                    Mark("hunter", patrol.Key.Number.ToString());
                    UniverseSaveFile.Save("DBF_SPAWN", 1);
                    Ok(courier.Follow(new RouteStop(home, home.Center, 17), new RouteStop(next)));
                    // The native order queue is separate from the API waypoint queue.
                    var revision = Session.Pilots.Revision(1);
                    OrderExecution.Apply(Session, 1, new PilotInput {
                        Command = Order.Gather, Option = Option.List, OrderDrone = 1, Chained = true,
                        Epoch = Session.Epoch, Ship = Session.Ship, OrderRevision = revision,
                        OrderLease = Session.Pilots.CaptureLease(1, 1, revision)
                    });
                    Check(PendingOrders(courier) == 1, "Follow-up was not queued");
                    Ok(Combat.Fire(transferWeapon, World.FindDrone(2).Native, World.FindDrone(3).Native, out _));
                    Mark("ordered");
                }
                var route = Motion.Route(courier.Native);
                var shot = TransferShot();
                initialHealth = World.FindDrone(3).Health;
                var cell = World.FindDrone(3).Upgrade(DroneUpgradeType.StealthField);
                if (cell == null || !(bool)AccessTools.Field(typeof(StealthUpgrade), "delayRechargeState").GetValue(cell)) return;
                var companion = Array.Find(Enemies.All, e => e.Kind == EnemyKind.Companion);
                if (companion?.Brain == null || !Seen("hunter") || TransferPatrol()?.Brain == null) return;
                if (route?.State != "NavigatingPath" || route.Points == null || route.Points.Length == 0 || shot == null ||
                    !Together("path", route.Room + "/" + MissionEntities.Identify(shot.Native) + "/" + initialHealth)) return;
                if (Session.Synchronizing) return;
                if (Host && !MissionControl.IsPaused)
                {
                    Ok(MissionControl.Pause());
                    World.FindDrone(2).Native.RegisterDirectionalHit(Vector3.left);
                    var friend = (DronesBestFriend)companion.Native;
                    friend.IgnoreTarget(World.FindDrone(3).Native, 17);
                    friend.StartTimedWag(9);
                    Ok(patrol.Pursue(courier.Native));
                    // A parked drone still has a direction for the next push.
                    var parked = World.FindDrone(3).Native;
                    parked.CurrentRawSpeed = 0;
                    parked.RotateForced(Quaternion.Euler(0, 0, 37));
                }
                if (!MissionControl.IsPaused || !Host && !Motion.KnockedBack(World.FindDrone(2).Native) ||
                    !CompanionReady() || TransferPatrol().State != "PatrolBotCombat") return;
                CheckParkedHeading();
                Check(TransferPatrol().Target == null, "Pursuit overwrote the patrol bot's general target");
                if (!Together("paused", UniverseSaveFile.Get("STAT_VDUN", 0).ToString())) return;
                if (Host) Mark("change");
            }
            else if (Host) Mark("terminate");
            Next();
            return;
        }
        if (scenario == "loss" && step == 8)
        {
            if (Host && !Seen("shot"))
            {
                if (patrol.Brain == null) return;
                patrol.Native.AttackTarget(World.FindDrone(1).Native, 7, true);
                Mark("shot");
            }
            var health = World.FindDrone(1).Health;
            if (health != initialHealth - 7 || !Together("damaged", health.ToString())) return;
            Log("Patrol hit before host loss, HP " + health);
            if (Host) Mark("terminate");
            Next();
            return;
        }
        if (scenario == "restart")
        {
            if (!Seen("fresh") || Session == null || !World.IsLoaded || !GlobalSettings.MissionStarted ||
                !Session.AllReady || Session.Count != count || Host && Session.Reconnects < 1) return;
            Check(Session.Slot == index && Session.Hosting == Host && Session.Generation == 1, "Restarted in wrong slot");
            string match = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
            Check(ReadMarker("initial") == match, "Different ship after restart");
            if (Together("resumed", match)) Finish("PASS");
            return;
        }
        if (Session != null && frames % 1500 == 0)
            Log("Recovery " + Session.Slot + " ready " + Session.LocalReady + " e" + Session.Epoch +
                " preparing " + Boarding.Preparing + " pending " + Session.ApplyingSnapshot + " log " + MissionLog.Reading +
                " final " + Session.Finalizing + " reject " + Session.RejectedInputs + " reconnect " + Session.Reconnecting);
        if (Session == null || Session.Generation < 2 || !Session.AllReady || Session.Count != (scenario == "loss" ? count - 1 : count) ||
            !World.IsLoaded || !GlobalSettings.MissionStarted) return;
        Check(Session.Hosting == (index == 1) && Session.Players[Session.HostSlot] == "Player 1", "Incorrect owner");
        var restored = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
        Check(original == restored, "Different regenerated ship " + restored + " vs " + original);
        Check(sharedMarker == 93 && Simulation.Suspended == (Session.Hosting ? SimulationSystem.None : SimulationSystem.All),
            "Promotion lost mod state or simulation control");
        Check(File.Exists(Path.Combine(GameFileHelper.GetBaseGameFileLocation(), "hosted.txt")) == Session.Hosting,
            "Wrong save owner");
        if (scenario == "loss")
            Check(World.FindDrone(1).Health == initialHealth - 7, "Host transfer lost or repeated the patrol hit");
        if (scenario == "migration" && Session.Hosting && !Seen("continued", index))
        {
            var courier = World.FindDrone(1);
            var queue = DuskersAPI.Navigation.QueueFor(courier);
            Check(courier.MovementState == "NavigatingPath" && queue?.Stops.Length == 2 &&
                queue.Stops[0].Point == (Vector2)courier.Room.Center && queue.Stops[0].DoorTimeout == 17 &&
                !queue.Stops[1].Room.IsBoardingVessel, "Host transfer lost a point, deadline or subsequent stop");
            Check(PendingOrders(courier) == 1 && results.Count == 0, "Host transfer lost or executed a queued order early");
            Check(TransferShot() != null && Combat.Cooldown(transferWeapon, World.FindDrone(2).Native) > 0,
                "Host transfer lost shot or cooldown");
            Check(transferTimer != null && transferTimer.Remaining > 0 && transferTimer.Remaining <= 120,
                "Host transfer lost the scheduled hazard");
            Check(MissionControl.IsPaused && !Session.Synchronizing, "Host transfer lost the manual pause");
            CheckParkedHeading();
            Check(CompanionReady() && ReadMarker("paused") == UniverseSaveFile.Get("STAT_VDUN", 0).ToString(),
                "Host transfer lost companion memory or counted an extra boarding");
            var hunter = TransferPatrol();
            Check(hunter?.State == "PatrolBotCombat" && hunter.Target == null &&
                ReferenceEquals(AccessTools.Field(typeof(Duskers.EnemyStates.StatePatrolBotCombat), "_combatTarget")
                    .GetValue(((PatrolBotBrain)hunter.Brain).StatePatrolBotCombat), courier.Native),
                "Host transfer lost the patrol bot's pursuit target");
            var hit = World.FindDrone(2).Native;
            Check((Vector3)AccessTools.Field(typeof(Drone), "_directionalForce").GetValue(hit) == Vector3.left &&
                (float)AccessTools.Field(typeof(Drone), "_directionalBrakesDelayTimer").GetValue(hit) == 0.35f,
                "Host transfer lost knockback or braking delay");
            Ok(MissionControl.Resume());
            Ok(MissionControl.SetSpeed(1));
            Mark("continued");
            Log("Promoted host resumed the active waypoint, queued room, shot, cooldown and hazard timer");
        }
        if (scenario == "migration")
        {
            if (!Seen("continued", 1) || World.FindDrone(3).Health == initialHealth || TransferShot() != null) return;
            if (results.Count == 0) return;
            if (!(World.FindDrone(3).Upgrade(DroneUpgradeType.StealthField) is StealthUpgrade field) ||
                field.CurrentPower <= 50) return;
            Check(results.Count == 1 && results[0].Contains("Player 1 > gather 1 list") && denied == 0,
                "Queued order repeated or changed owner after transfer");
            Check(Session.Pilots.Owner(2) == 0 && Session.Pilots.Position(2, 1) == 1, "Lost pilot queue on transfer");
            Check(World.FindDrone(3).Health == initialHealth - 3 && transferredHits == (Session.Hosting ? 1 : 0),
                "Transferred projectile did not hit exactly once on the new host");
        }
        Mark("restored", restored);
        for (int i = scenario == "loss" ? 1 : 0; i < count; i++)
            if (!Seen("restored", i)) return;
        Finish("PASS");
    }

    static void CheckParkedHeading()
    {
        var drone = World.FindDrone(3).Native;
        var direction = Quaternion.Euler(0, 0, 37) * Vector3.up;
        Check(drone.CurrentRawSpeed == 0 && Vector3.Distance(drone.GetVelocityVectorRawNoDelta(1), direction) < 0.001f,
            "Stopped drone lost its heading");
    }
}
