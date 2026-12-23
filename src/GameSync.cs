using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class GameSync
    {
        internal static GameSync Active { get; private set; }
        WorldFrame latest;
        internal readonly MotionSync Motion = new MotionSync();
        internal readonly EnemySync Enemies = new EnemySync();
        internal readonly CombatSync Effects = new CombatSync();
        internal readonly DropSync Drops = new DropSync();
        internal readonly Reconciliation Checks = new Reconciliation();

        public void Render()
        {
            if (game.Stage == Stage.Mission && World.IsLoaded && GlobalSettings.MissionStarted) Motion.Render(game);
        }
        CampaignSnapshot pendingFleet;
        byte[] published, history, fleetState;
        CrewNavigation navigation;
        int appliedRevision;
        byte[] appliedFleet = new byte[0];
        float nextFleet, nextHistory, nextCheckpoint;
        WorldFrame restoring;
        int fleetEpoch;
        string appliedMission;
        float nextTransition;
        bool pausedHere, announcedPause;
        public bool Guest { get; private set; }
        static bool following { get => NavigationGuard.Applying; set => NavigationGuard.Applying = value; }
        IDisposable terminal, boarding, travel;
        readonly GuestControls controls = new GuestControls();

        Session game;
        IDisposable exit, loading, actions;
        int lastReady = -1;
        public void Join(ModContext mod, Session session)
        {
            Active = this;
            NativePiloting.Game = game = session;
            Guest = !game.Hosting;
            navigation = new CrewNavigation();
            if (!Guest)
            {
                game.ExecuteFleet = ExecuteFleet;
                game.PrepareLaunch = () =>
                {
                    CrewNavigation.Dismiss();
                    CaptureFleet(GlobalSettings.GameState.ThePlayer, true);
                    game.SealFleet();
                };
            }
            game.Notification += Show;
            actions = GameActions.Before.Subscribe(mod, request =>
            {
                if (NavigationGuard.HostAction) return;
                string name = request.Name;
                if (NavigationGuard.Browse && (name == "map.view" || name == "map.select-ship" ||
                    name == "map.select-system" || name == "map.preview")) return;
                if (Guest && World.IsLoaded && !Authority.LocalAction(name))
                {
                    request.Cancel("Use the shared terminal.");
                    return;
                }
                if (name.StartsWith("map.", StringComparison.Ordinal) || name.StartsWith("travel.", StringComparison.Ordinal) ||
                    name.StartsWith("boarding.", StringComparison.Ordinal) || name.StartsWith("takeover.", StringComparison.Ordinal) ||
                    name.StartsWith("cargo.", StringComparison.Ordinal) || name.StartsWith("ship.", StringComparison.Ordinal) ||
                    name == "drone.grant" || name == "fleet.note" || name == "campaign.reset" ||
                    name == "mission.extract" || name == "mission.restart" || name == "mission.start")
                    request.Cancel(Guest ? "The host manages the campaign." : "Waiting for players.");
            });
            loading = Screens.Loading.Subscribe(mod, progress =>
            {
                if (progress.Status != null && !progress.Status.StartsWith("Co-op "))
                    progress.Status = "Co-op " + game.ReadyCount + "/" + game.Count + "   " + progress.Status;
            });
            terminal = Terminal.Executing.Subscribe(mod, command =>
            {
                if (!World.IsLoaded) return;
                if (string.Equals(command.Name, "coop", StringComparison.OrdinalIgnoreCase))
                    Checks.Command(command, game, Motion);
                else if (!game.AllReady) command.Cancel("Waiting for players.");
                else controls.Command(command, game, mod);
            });
            exit = MissionControl.ExitRequested.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host starts extraction.");
            });
            boarding = Boarding.Checking.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host starts boarding.");
                if (!Guest && game.AllReady && !game.Finalizing) CaptureFleet(GlobalSettings.GameState.ThePlayer, true);
            });
            travel = Travel.Departing.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host chooses travel.");
            });
        }

        internal void Recover()
        {
            using (var reader = new BinaryReader(new MemoryStream(game.RestoreCampaign, false))) ReadSnapshot(reader);
            using (var reader = new BinaryReader(new MemoryStream(game.RestoreFrame, false)))
            {
                restoring = WorldFrame.Read(reader);
                if (reader.BaseStream.Position != reader.BaseStream.Length || restoring.Stage != game.Stage ||
                    restoring.Dock != game.Ship || restoring.Galaxy != pendingFleet.Chart.Galaxy || restoring.Gate)
                    throw new InvalidDataException("Invalid recovery state. Resume the last hosted save.");
            }
        }

        public void Clear()
        {
            MissionMessages.Clear();
            HazardFrame.Clear();
            if (game != null) game.Notification -= Show;
            Active = null;
            NativePiloting.Game = game = null;
            NavigationGuard.Map = null;
            loading?.Dispose();
            exit?.Dispose();
            actions?.Dispose();
            loading = exit = actions = null;
            lastReady = -1;
            terminal?.Dispose();
            boarding?.Dispose();
            travel?.Dispose();
            terminal = boarding = travel = null;
            if (pausedHere && World.IsLoaded) MissionControl.Resume();
            pausedHere = announcedPause = Guest = following = false;
            appliedMission = null;
            latest = restoring = null;
            nextCheckpoint = 0;
            pendingFleet = null;
            published = history = fleetState = null;
            appliedRevision = 0;
            navigation = null;
            nextHistory = nextFleet = fleetEpoch = 0;
            CampaignJournal.Clear();
            nextTransition = 0;
            controls.Clear();
            Departure.Clear();
            MissionLog.Clear();
            Motion.Clear();
            Enemies.Clear();
            Effects.Clear();
            Drops.Clear();
            Checks.Clear();
        }

        public void Write(BinaryWriter writer)
        {
            // The host publishes the start packet before the local scene joins.
            if (game == null) writer.Write((byte)Stage.Loading);
            else WorldFrame.Write(writer, Drops, !game.AllReady);
        }
        public void Read(BinaryReader reader) => latest = WorldFrame.Read(reader);
        public void ReadSnapshot(BinaryReader reader)
        {
            pendingFleet = CampaignSnapshot.Read(reader);
            if (game != null) game.ApplyingSnapshot = true;
        }
        public PilotInput ReadInput() => controls.Read();

        bool ExecuteFleet(int slot, FleetEdit[] edits)
        {
            if (World.IsLoaded || Travel.IsMoving || Maps.Universe == null || Maps.Universe.IsInTravelMode ||
                Boarding.Preparing != (game.Stage == Stage.Boarding) || fleetState == null) return false;
            var player = GlobalSettings.GameState.ThePlayer;
            // Native host actions can run between captures, even in this frame.
            if (!Protocol.Matches(fleetState, FleetOperations.State(player)))
            {
                CaptureFleet(player, true);
                return false;
            }
            if (!FleetOperations.Apply(edits, fleetState)) return false;
            CaptureFleet(player, true, slot);
            CrewNavigation.Refresh(game, slot);
            SystemOverlayUI.Instance?.RefreshDroneInfo();
            SystemOverlayUI.Instance?.RefreshPlayerShipInfo();
            return true;
        }

        void CaptureFleet(LocalPlayer player, bool force, int editor = -1)
        {
            float now = Time.realtimeSinceStartup;
            if (!force && game.Epoch == fleetEpoch && now < nextFleet && fleetState != null &&
                BitConverter.ToInt32(fleetState, 0) == player.Inventory.Scrap) return;
            nextFleet = now + 0.15f;
            if (force || history == null || game.Epoch != fleetEpoch || now >= nextHistory)
            {
                nextHistory = now + 1;
                history = CampaignSnapshot.Archive();
            }
            var state = FleetOperations.State(player);
            bool changed = fleetState == null || !Protocol.Matches(fleetState, state);
            if (changed)
            {
                fleetState = state;
                game.FleetChanged(editor < 0 ? game.HostSlot : editor);
            }
            var bytes = CampaignSnapshot.Capture(player, history);
            if (!force && now < nextCheckpoint && !changed && game.Epoch == fleetEpoch && published != null && Protocol.Matches(published, bytes)) return;
            game.SetSnapshot(published = bytes);
            nextCheckpoint = now + 3;
            if (!Travel.IsMoving && !Maps.Universe.IsInTravelMode &&
                (game.Stage == Stage.Boarding || game.Stage == Stage.Map))
            {
                using (var buffer = new MemoryStream())
                using (var writer = new BinaryWriter(buffer))
                {
                    WorldFrame.Write(writer, Drops, true);
                    if (buffer.Length > 1 && buffer.GetBuffer()[0] == (byte)game.Stage)
                        game.SetCheckpoint(buffer.ToArray());
                }
            }
            fleetEpoch = game.Epoch;
        }

        void Show(WorldEvent value)
        {
            if (value.Native)
            {
                MissionMessages.Receive(game, value);
                return;
            }
            if (value.Kind == EventKind.Damage || value.Kind == EventKind.Projectile || value.Kind == EventKind.Effect)
            {
                if (Guest && game.Stage == Stage.Mission) Effects.Enqueue(value);
                return;
            }
            if (ConsoleWindow3.Instance == null) return;
            foreach (string line in value.Describe(game.Players).Split('\n'))
                MissionMessages.Local(line, value.Kind == EventKind.CommandResult && value.Position != 0
                    ? ConsoleMessageType.Warning : ConsoleMessageType.Healthy);
        }

        public void PrepareHost()
        {
            game.StableMap = false;
            if (game.Restoring)
            {
                if (Maps.View == GalaxyMapState.None || MissionLog.Reading || Dialogs.Visible) return;
                if (nextTransition == 0) nextTransition = Time.realtimeSinceStartup + 0.5f;
                following = true;
                try { latest = restoring; Follow(game.Slot); }
                finally { following = false; }
                if (pendingFleet == null && game.LocalReady && restoring != null)
                {
                    if (game.Stage == Stage.Boarding && !Boarding.Preparing) return;
                    OnlineRun.Promote();
                    game.Restored();
                    restoring = null;
                }
                return;
            }
            if (!GlobalSettings.GameStateIsLoaded) return;
            var player = GlobalSettings.GameState?.ThePlayer;
            var dock = player?.CurrentDockedDungeon;
            if (dock == null || player.CurrentStarSystem == null) return;
            var mission = Mission.Current;
            if (mission == null)
            {
                if (Maps.View == GalaxyMapState.None || Maps.Galaxy == null) return;
                NavigationGuard.Map = GalaxyMapManager.Instance;
                game.Views[game.HostSlot] = CrewNavigation.Current;
                game.Begin(Boarding.Preparing ? Stage.Boarding : Stage.Map,
                    WorldFrame.DockedAt(player), WorldFrame.Destination(player).InternalId, GalaxySaveFile.CurrentGalaxyID);
                if (!Travel.IsMoving)
                {
                    game.StableMap = game.Stage == Stage.Map && !Maps.Universe.IsInTravelMode &&
                        !Maps.Universe.IsJumpingToGalaxy && !MissionLog.Reading;
                    if (game.RestartMission && game.Stage == Stage.Boarding && game.AllReady && !game.Finalizing)
                    {
                        game.RestartMission = false;
                        game.PrepareLaunch();
                    }
                    if (!game.Finalizing) CaptureFleet(player, false);
                    else if (game.CanLaunch)
                    {
                        // Do not launch a local edit which raced the final broadcast.
                        if (!Protocol.Matches(fleetState, FleetOperations.State(player)))
                        {
                            CaptureFleet(player, true);
                            return;
                        }
                        game.Launching = true;
                        var result = Boarding.Ready(true);
                        if (!result.Succeeded)
                        {
                            game.Launching = false;
                            game.FleetNotice = result.Reason;
                        }
                        return;
                    }
                    if (!MissionLog.Reading) game.Ready();
                }
                return;
            }
            if (GlobalSettings.GameIsOver)
            {
                if (game.Stage != Stage.Ended) OnlineRun.Finish();
                game.Begin(Stage.Ended, dock.InternalId);
                return;
            }
            game.Begin(mission.IsExiting ? Stage.Exiting : Stage.Mission, dock.InternalId);
            if (mission.IsExiting || ConsoleWindow3.Instance == null) return;
            // Never release a player's own pause. The network pump continues
            // on real time even when the simulation clock is stopped.
            bool eligible = mission.HasStarted && !GlobalSettings.ShowingGameOverlayWindow &&
                (!MissionControl.IsPaused || pausedHere);
            float now = Time.realtimeSinceStartup;
            if (game.UpdatePause(now, eligible))
            {
                if (!MissionControl.IsPaused) pausedHere = MissionControl.Pause().Succeeded;
                if (!pausedHere) game.UpdatePause(now, false);
            }
            else if (pausedHere && (!MissionControl.IsPaused || MissionControl.Resume().Succeeded))
                pausedHere = false;
            int mask = 0;
            foreach (var drone in DroneManager.Instance.dronesList)
                if (drone != null && !drone.IsDead && !drone.IsInSpace && drone.DroneNumber >= 1 &&
                    drone.DroneNumber <= PilotTable.Drones) mask |= 1 << drone.DroneNumber;
            for (int d = 1; d <= PilotTable.Drones; d++)
                if ((mask & 1 << d) == 0) game.Pilots.Disable(d);
            game.Available = mask;
            if (!mission.HasStarted && (MissionLog.Reading || GlobalSettings.ShowingGameOverlayWindow)) return;
            game.Ready();
            if (game.AllReady && !mission.HasStarted) MissionControl.Start(true);
        }

        public void Update(ModContext mod)
        {
            MissionMessages.Flush(game);
            Checks.ReportOverflow(game, mod);
            if (!World.IsLoaded && (game.Stage == Stage.Map || game.Stage == Stage.Boarding))
            {
                CrewNavigation.BoardingPanels(game);
                game.Views[game.Slot] = CrewNavigation.Current;
                if (Guest && game.Stage == Stage.Map && game.Views[game.HostSlot] != CrewView.Travel &&
                    !Travel.IsMoving && !Boarding.Preparing && !game.Reconnecting &&
                    (DialogUI.Instance == null || !DialogUI.Instance.IsShowing) && Input.GetKeyDown(KeyCode.F))
                    game.FollowHost = !game.FollowHost;
                if (game.FleetNotice != null)
                {
                    Screens.Notify(mod, game.FleetNotice, 4);
                    game.FleetNotice = null;
                }
            }
            if (game.Reconnecting)
            {
                controls.Clear();
                if (Guest && World.IsLoaded && GlobalSettings.MissionStarted && !MissionControl.IsPaused)
                {
                    following = true;
                    try { pausedHere = MissionControl.Pause().Succeeded; }
                    finally { following = false; }
                }
            }
            if (Guest)
            {
                following = true;
                try { Follow(game.Slot); }
                finally { following = false; }
            }
            else game.ApplyOrders((slot, input) => OrderExecution.Apply(game, slot, input));
            Departure.Tick(game);
            MissionLog.Tick(game);
            if (announcedPause != game.Synchronizing)
            {
                announcedPause = game.Synchronizing;
                if (ConsoleWindow3.Instance != null && game.Stage == Stage.Mission)
                    MissionMessages.Local(announcedPause ?
                        "Syncing with the host. Mission paused." : "Sync pause ended.", ConsoleMessageType.Healthy);
            }
            if (game.Stage == Stage.Map && !World.IsLoaded)
            {
                HazardFrame.Clear();
                Departure.Clear();
                MissionLog.Clear();
                if (appliedMission != null)
                {
                    navigation = new CrewNavigation();
                    appliedMission = null;
                    Motion.Clear();
                    Enemies.Clear();
                    Effects.Clear();
                    Drops.Clear();
                }
            }
            int current = game.Reconnecting ? -2 : game.AllReady ? -1 : game.ReadyCount;
            if (lastReady == current) return;
            lastReady = current;
            string text = game.Reconnecting ? "Reconnecting to host..." : game.AllReady ? "All operators ready." :
                "Loading operators   " + current + "/" + game.Count;
            if (ConsoleWindow3.Instance != null) MissionMessages.Local(text, ConsoleMessageType.Healthy);
            else if (Maps.View != GalaxyMapState.None) Screens.Notify(mod, text, 2);
        }

        public void Follow(int slot)
        {
            var frame = latest;
            if (frame == null || frame.Stage == Stage.Loading || !GlobalSettings.GameStateIsLoaded) return;
            latest = null;
            var player = GlobalSettings.GameState?.ThePlayer;
            if (player?.CurrentDockedDungeon == null || player.CurrentStarSystem == null) return;
            if (World.IsLoaded)
            {
                var mission = Mission.Current;
                // The host may have finished extraction while this connection
                // was down. Rejoin through the native map and apply its snapshot.
                if (mission != null && frame.Stage != Stage.Exiting &&
                    (frame.Stage != Stage.Mission || frame.Dock != player.CurrentDockedDungeon.InternalId) &&
                    game.Reconnects > 0 && Time.realtimeSinceStartup >= nextTransition)
                {
                    nextTransition = Time.realtimeSinceStartup + 1;
                    Checks.Repair(game, "Missed extraction");
                    Departure.CatchUp();
                    return;
                }
                if (frame.Stage == Stage.Exiting && frame.Dock == player.CurrentDockedDungeon.InternalId)
                {
                    if (mission != null && !mission.IsExiting)
                    {
                        ApplyCrew(frame, true);
                    }
                    frame.Results?.Follow();
                    return;
                }
                if (mission == null || mission.IsExiting) return;
                if (frame.Stage == Stage.Mission && frame.Dock == player.CurrentDockedDungeon.InternalId)
                    ApplyMission(frame, mission, slot);
                else if (frame.Stage == Stage.Map && mission.HasStarted)
                    game.RequestResync();
                return;
            }
            if (frame.Stage == Stage.Exiting)
            {
                if (game.Reconnects > 0 && frame.Results != null) game.Ready();
                return;
            }
            if (Maps.View == GalaxyMapState.None ||
                Travel.IsMoving || Time.realtimeSinceStartup < nextTransition) return;
            NavigationGuard.Map = GalaxyMapManager.Instance;
            FollowMap(frame, player);
        }

        void FollowMap(WorldFrame frame, LocalPlayer player)
        {
            if (Maps.View != GalaxyMapState.Universe && Maps.View != GalaxyMapState.StarSystems &&
                Maps.View != GalaxyMapState.Dungeons) return;
            if (Maps.Galaxy == null || Maps.Universe.IsJumpingToGalaxy && !Maps.Universe.IsReadOnlyGalaxy) return;
            bool board = frame.Stage == Stage.Boarding || frame.Stage == Stage.Mission;
            bool moving = Maps.Galaxy.InternalID != frame.Galaxy || player.CurrentStarSystem.InternalId != frame.SystemId ||
                frame.Dock != 0 && player.CurrentDockedDungeon.InternalId != frame.Dock || frame.Gate ||
                game.Views[game.HostSlot] == CrewView.Travel;
            navigation.Override(board, moving);
            if (Maps.Galaxy.InternalID != frame.Galaxy)
            {
                nextTransition = Time.realtimeSinceStartup + 0.5f;
                StarChart.Jump(frame.Galaxy, frame.Preview);
                return;
            }
            if (pendingFleet != null && pendingFleet.Chart.Galaxy == frame.Galaxy &&
                player.CurrentStarSystem.InternalId == frame.SystemId &&
                (frame.Dock == 0 || player.CurrentDockedDungeon.InternalId == frame.Dock))
            {
                if (!moving && !board && appliedRevision == game.FleetRevision)
                    Checks.CheckMap(game, player, true);
                pendingFleet.Chart.Apply();
                if (appliedRevision != game.FleetRevision || !Protocol.Matches(FleetFrame.Capture(player), appliedFleet))
                {
                    pendingFleet.Fleet.Apply(player);
                    frame.Resources.Apply(player);
                    appliedFleet = FleetFrame.Capture(player);
                    appliedRevision = game.FleetRevision;
                    CrewNavigation.Refresh(game, game.FleetEditor);
                }
                pendingFleet.Journal.Apply();
                pendingFleet = null;
                game.ApplyingSnapshot = false;
                Checks.CaptureMap(player);
            }
            if (Boarding.Preparing)
            {
                if (pendingFleet != null) return;
                if (frame.Stage == Stage.Mission)
                {
                    if (player.CurrentDockedDungeon.InternalId != frame.Dock)
                        throw new IOException("Boarding target mismatch.");
                    if (Boarding.Ready(true).Succeeded) nextTransition = Time.realtimeSinceStartup + 1;
                }
                else if (frame.Stage == Stage.Boarding)
                {
                    frame.Resources.Apply(player);
                    if (game.Finalizing)
                    {
                        CrewNavigation.Dismiss();
                        game.ConfirmFleet(appliedRevision);
                    }
                    game.Ready();
                }
                else if (!board)
                    navigation.Cancel();
                return;
            }
            if (player.CurrentStarSystem.InternalId != frame.SystemId)
            {
                var system = Array.Find(Maps.Systems, s => s.InternalId == frame.SystemId);
                if (system == null) throw new IOException("Different star systems. Check game and mod versions.");
                if (Maps.View != GalaxyMapState.StarSystems) Maps.SwitchTo(GalaxyMapState.StarSystems);
                else if (!Travel.Jump(system).Succeeded && !Travel.IsMoving)
                {
                    // A reconnect can skip an entire trip. Only the host pays.
                    AccessTools.Method(typeof(GalaxyMapManager), "SetPlayerShipStarSystem")
                        .Invoke(GalaxyMapManager.Instance, new object[] { system, true });
                }
                return;
            }
            if (Maps.SelectedShip == null && Maps.View == GalaxyMapState.Dungeons) return;
            var ships = Maps.Locations;
            // The new system can exist for several frames before its ships are populated.
            bool populated = frame.Locations != null && frame.Locations.Apply();
            bool travel = frame.Dock != 0 && player.CurrentDockedDungeon.InternalId != frame.Dock;
            if (!travel && frame.Stage == Stage.Map && (populated || !game.FollowHost) && (frame.Dock == 0 || ships.Length > 0))
            {
                frame.Resources.Apply(player);
                Checks.CheckMap(game, player);
                if (!MissionLog.Reading && pendingFleet == null) game.Ready();
            }
            if (!board && navigation.Independent(game, frame, moving)) return;
            var view = board || travel ? GalaxyMapState.Dungeons : frame.View;
            if (!frame.Gate && Maps.Universe.IsInTravelMode) Maps.Universe.EndTravelMode(true);
            if (frame.Gate && !Maps.Universe.IsInTravelMode && !travel && Maps.View == GalaxyMapState.Dungeons)
            {
                Travel.RequestGate();
                return;
            }
            if (view != Maps.View)
            {
                if (view == GalaxyMapState.Dungeons && Maps.View == GalaxyMapState.StarSystems)
                {
                    var preview = Array.Find(Maps.Systems, s => s.InternalId == frame.SelectedSystem);
                    if (travel || board || preview == null || preview == Maps.CurrentSystem) Maps.SwitchTo(view);
                    else Maps.Preview(preview);
                }
                else Maps.SwitchTo(view);
                return;
            }
            if (view == GalaxyMapState.Universe)
            {
                var galaxy = Array.Find(Maps.Galaxies, g => g.InternalID == frame.SelectedGalaxy);
                var current = frame.Gate ? Maps.Universe.selectedTravelNode : Maps.Universe.selectedViewNode;
                if (galaxy != null && current != galaxy)
                    AccessTools.PropertySetter(typeof(UniverseMapManager), frame.Gate ? "selectedTravelNode" :
                        "selectedViewNode").Invoke(Maps.Universe, new object[] { galaxy });
                return;
            }
            if (view == GalaxyMapState.StarSystems)
            {
                var selected = Array.Find(Maps.Systems, s => s.InternalId == frame.SelectedSystem);
                if (selected != null && selected != Maps.SelectedSystem) Maps.Select(selected);
                return;
            }
            if (view != GalaxyMapState.Dungeons) return;
            if (Maps.SelectedShip?.Parent != null && (travel || board || frame.SelectedSystem != 0) &&
                Maps.SelectedShip.Parent.InternalId != (travel || board ? frame.SystemId : frame.SelectedSystem))
            {
                Maps.SwitchTo(GalaxyMapState.StarSystems);
                return;
            }
            if (travel)
            {
                var ship = Array.Find(ships, s => s.InternalId == frame.Dock);
                if (ship != null && !Travel.Visit(ship).Succeeded && !Travel.IsMoving)
                    AccessTools.Method(typeof(GalaxyMapManager), "SetPlayerShipDungeon")
                        .Invoke(GalaxyMapManager.Instance, new object[] { ship, true });
                return;
            }
            int target = board ? frame.Dock : frame.Selected;
            var list = Maps.SelectedShip?.Parent?.Dungeons;
            var selection = list?.Find(ship => ship.InternalId == target);
            if (selection == null) return;
            if (selection != Maps.SelectedShip) Maps.Select(selection);
            else if (board && !MissionLog.Reading && !Dialogs.Visible && Boarding.Open().Succeeded) nextTransition = Time.realtimeSinceStartup + 0.4f;
        }

        static bool SamePoint(Vector3 a, Vector3 b) => Mathf.Abs(a.x - b.x) < 0.1f && Mathf.Abs(a.y - b.y) < 0.1f;

        void ApplyCrew(WorldFrame frame, bool instant)
        {
            frame.Hardware.Apply();
            Motion.Apply(frame.Drones, instant);
            frame.Salvage.Apply();
            Drops.Apply(frame.Drops);
        }

        void ApplyMission(WorldFrame frame, MissionSnapshot mission, int slot)
        {
            if (ConsoleWindow3.Instance == null) return;
            var rooms = World.Rooms;
            var doors = World.Doors;
            if (mission.Id != appliedMission)
            {
                if (rooms.Length != frame.Rooms.Length || doors.Length != frame.Doors.Length)
                    throw new IOException("Ship layouts differ. Check game and mod versions.");
                for (int i = 0; i < rooms.Length; i++)
                    if (rooms[i].IsBoardingVessel != frame.Rooms[i].Boarding ||
                        !frame.Rooms[i].Boarding && !SamePoint(rooms[i].Center, frame.Rooms[i].Center))
                        throw new IOException("Room coordinates differ from host.");
                for (int i = 0; i < doors.Length; i++)
                    if (doors[i].IsAirlock != frame.Doors[i].Airlock || !SamePoint(doors[i].Position, frame.Doors[i].Position))
                        throw new IOException("Door coordinates differ from host.");
                appliedMission = mission.Id;
                Motion.Clear();
                Enemies.Clear();
                Drops.Clear();
                controls.Clear();
                World.FindDrone(slot + 1)?.Select();
            }
            bool snap = Checks.CheckMission(game, frame, this, rooms, doors);
            foreach (var device in frame.Devices) device.Apply(true);
            for (int i = 0; i < rooms.Length; i++) frame.Rooms[i].Apply(rooms[i]);
            for (int i = 0; i < doors.Length; i++) frame.Doors[i].Apply(doors[i]);
            foreach (var device in frame.Devices) device.Apply(false);
            frame.Resources.Apply(GlobalSettings.GameState.ThePlayer);
            ApplyCrew(frame, snap || !mission.HasStarted || frame.Paused);
            Enemies.Apply(frame.Enemies);
            Effects.Render(Enemies);
            if (!frame.Log.Follow()) return;
            game.Ready();
            if (!mission.HasStarted)
            {
                if (frame.Started && game.AllReady) MissionControl.Start(true);
                return;
            }
            if (frame.Paused && !MissionControl.IsPaused) pausedHere = MissionControl.Pause().Succeeded;
            if (!frame.Paused && pausedHere && MissionControl.Resume().Succeeded) pausedHere = false;
            if (frame.Speed > 0 && frame.Speed != MissionControl.Speed) MissionControl.SetSpeed(frame.Speed);
            if (frame.Paused || Mathf.Abs(MissionControl.Seconds - frame.Seconds) > 0.15f) MissionControl.SetTimer(frame.Seconds);
            frame.Hazards.Apply();
            frame.Systems.Apply();
            game.AppliedWorld();
        }
    }
}
