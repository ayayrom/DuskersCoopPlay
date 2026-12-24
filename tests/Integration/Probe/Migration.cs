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
        readonly int[] sent = new int[4], received = new int[4];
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
                restarted = true;
                Array.Clear(sent, 0, sent.Length);
                Array.Clear(received, 0, received.Length);
            }
            Owner = new IntPtr(probe.Seen("extract-owner") ? 1 : probe.Seen("combat-owner") ? 2 :
                probe.Seen("board-owner") ? 1 : probe.Seen("change") ? 2 : 1);
            return true;
        }

        string FileName(int from, int to, int n) => Path.Combine(probe.sync, (restarted ? "fresh-" : "frame-") + from + "-" + to + "-" + n);
        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            int to = peer.ToInt32() - 1;
            var file = FileName(probe.index, to, sent[to]++);
            using (var stream = File.Create(file + ".tmp")) stream.Write(packet, 0, length);
            File.Move(file + ".tmp", file);
            return true;
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            peer = IntPtr.Zero;
            for (int from = 0; from < probe.count; from++)
            {
                if (from == probe.index) continue;
                var file = FileName(from, probe.index, received[from]);
                if (!File.Exists(file)) continue;
                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); } catch (IOException) { continue; }
                received[from]++;
                peer = new IntPtr(from + 1);
                bytes.CopyTo(packet, 0);
                return bytes.Length;
            }
            return 0;
        }

        public void Close(IntPtr peer) { }
        public void Dispose() { }
    }

    [HarmonyPatch(typeof(CoopPlay.Plugin), "CreateRelay")]
    static class SimulatedLobby
    {
        internal static Probe current;
        internal static string Code;
        static bool Prefix(bool hosting, string lobbyCode, ref IRelay __result)
        {
            Check(hosting == current.Host && JoinCode.Parse(lobbyCode) == lobbyCode && lobbyCode != null,
                "Invalid private lobby request");
            if (!hosting) Check(lobbyCode == current.ReadMarker("code"), "Joined the wrong lobby");
            Code = lobbyCode;
            __result = new TestRelay(current);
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
                original = state;
                if (Host) Mark("change");
                Next();
                break;
            case 5:
                if (generation != 2 || Session.Stage != Stage.Map || Maps.SelectedShip == null ||
                    !Together("map-restored", state)) return;
                Check(state == original, "Map recovery changed dock");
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
                if (Host) Mark("combat-owner");
                Next();
                break;
            case 9:
                if (generation != 4 || !GlobalSettings.MissionStarted || !World.IsLoaded ||
                    !Together("combat-restored", state)) return;
                Check(state == original, "Mission recovery changed dock");
                if (Session.Hosting)
                {
                    if (Session.Synchronizing || MissionControl.IsPaused || BoardingShip.Instance.IsRedockingShip) return;
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    var result = MissionControl.Extract();
                    if (!result.Succeeded && !Dialogs.Visible) result = MissionControl.Extract();
                    Check(DungeonManager.Instance.IsExiting, "Extraction failed " + result.Reason);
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
                if (Host && !Seen("ordered"))
                {
                    // Hold the first waypoint long enough to observe it on every client.
                    Ok(MissionControl.SetSpeed(0.05f));
                    var home = courier.Room;
                    var next = Array.Find(World.Rooms, r => !r.IsBoardingVessel);
                    Ok(courier.Follow(new RouteStop(home, home.Center, 17), new RouteStop(next)));
                    Ok(Combat.Fire(transferWeapon, World.FindDrone(2).Native, World.FindDrone(3).Native, out _));
                    Mark("ordered");
                }
                var route = Motion.Route(courier.Native);
                var shot = TransferShot();
                initialHealth = World.FindDrone(3).Health;
                if (route?.State != "NavigatingPath" || route.Points == null || route.Points.Length == 0 || shot == null ||
                    !Together("path", route.Room + "/" + MissionEntities.Identify(shot.Native) + "/" + initialHealth)) return;
                if (Session.Synchronizing) return;
                if (Host && !MissionControl.IsPaused) Ok(MissionControl.Pause());
                if (!MissionControl.IsPaused || !Together("paused")) return;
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
            Check(TransferShot() != null && Combat.Cooldown(transferWeapon, World.FindDrone(2).Native) > 0,
                "Host transfer lost shot or cooldown");
            Check(transferTimer != null && transferTimer.Remaining > 0 && transferTimer.Remaining <= 120,
                "Host transfer lost the scheduled hazard");
            Check(MissionControl.IsPaused && !Session.Synchronizing, "Host transfer lost the manual pause");
            Ok(MissionControl.Resume());
            Ok(MissionControl.SetSpeed(1));
            Mark("continued");
            Log("Promoted host resumed the active waypoint, queued room, shot, cooldown and hazard timer");
        }
        if (scenario == "migration")
        {
            if (!Seen("continued", 1) || World.FindDrone(3).Health == initialHealth || TransferShot() != null) return;
            Check(Session.Pilots.Owner(2) == 0 && Session.Pilots.Position(2, 1) == 1, "Lost pilot queue on transfer");
            Check(World.FindDrone(3).Health == initialHealth - 3 && transferredHits == (Session.Hosting ? 1 : 0),
                "Transferred projectile did not hit exactly once on the new host");
        }
        Mark("restored", restored);
        for (int i = scenario == "loss" ? 1 : 0; i < count; i++)
            if (!Seen("restored", i)) return;
        Finish("PASS");
    }
}
