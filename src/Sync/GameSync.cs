using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class GameSync
    {
        internal static GameSync Active { get; private set; }
        WorldFrame latest;
        internal readonly MotionSync Motion = new MotionSync();
        internal readonly EnemySync Enemies = new EnemySync();
        internal readonly CombatSync Effects = new CombatSync();
        internal readonly DropSync Drops = new DropSync();
        internal readonly System.Collections.Generic.List<CollectorFrame.Credit> RecoveredItems =
            new System.Collections.Generic.List<CollectorFrame.Credit>();
        internal readonly Reconciliation Checks = new Reconciliation();

        readonly CrewPanel crew = new CrewPanel();
        readonly GalaxyHistory.Cache galaxies = new GalaxyHistory.Cache();
        readonly BinaryWriter missionHistory = new BinaryWriter(new MemoryStream(8192));
        BinaryWriter campaignBuffer;
        readonly Action<int, PilotInput> applyOrder;
        CrewHighlights highlights;

        internal GameSync() => applyOrder = (slot, input) => OrderExecution.Apply(game, slot, input);

        public void Render()
        {
            crew.Display(game);
            highlights.Render(game);
            if (game.Stage != Stage.Mission || !World.IsLoaded || !GlobalSettings.MissionStarted) return;
            if (Guest)
            {
                if (heldTime.HasValue) GlobalSettings.MissionTime = heldTime.Value;
                Motion.Render(game);
                Drops.Render();
            }

            // A room can finish appearing after the local player switches to the
            // schematic. Hide only the drone view, leaving discovery and scans intact.
            if (GlobalSettings.cameraMode == CameraMode.Drone) LooseEquipment.RenderHardware();
            if (GlobalSettings.cameraMode != CameraMode.Schematic) return;
            var manager = DroneManager.Instance;
            if (manager.DroneCamera.gameObject.activeInHierarchy) manager.DeactivateDroneCamera();
            foreach (var room in DungeonManager.Instance.rooms)
                if (room != null && room.IsVisible) room.Hide();
        }
        CampaignSnapshot pendingFleet;
        byte[] published, publishedMods, history, fleetState;
        CrewNavigation navigation;
        int appliedRevision;
        byte[] appliedFleet = new byte[0];
        float nextFleet, nextHistory, nextCheckpoint;
        WorldFrame restoring;
        int fleetEpoch, appliedEpoch;
        string appliedMission;
        float nextTransition;
        bool pausedHere, announcedPause;
        float? heldTime;
        public bool Guest { get; private set; }
        static bool following { get => NavigationGuard.Applying; set => NavigationGuard.Applying = value; }
        IDisposable terminal, boarding, travel;
        internal readonly GuestControls controls = new GuestControls();

        Session game;
        IDisposable exit, loading, actions;
        int lastReady = -1;
        public void Join(ModContext mod, Session session)
        {
            Active = this;
            highlights = new CrewHighlights(mod);
            NativePiloting.Game = game = session;
            Guest = !game.Hosting;
            if (pendingFleet != null) game.ApplyingSnapshot = true;
            navigation = new CrewNavigation();
            if (!Guest)
            {
                // A former host can be promoted again. Unity's Mono cannot
                // grow a MemoryStream after its capacity was reset to zero.
                campaignBuffer = new BinaryWriter(new MemoryStream());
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
                string name = request.Name;
                if ((name.StartsWith("equipment.", StringComparison.Ordinal) || name.StartsWith("story.edit.", StringComparison.Ordinal)) &&
                    (Guest || game.Restoring || Rebuilding))
                {
                    request.Cancel("The host manages shared equipment and objectives.");
                    return;
                }
                if (NavigationGuard.HostAction) return;
                if (NavigationGuard.Browse && (name == "map.view" || name == "map.select-ship" ||
                    name == "map.select-system" || name == "map.preview")) return;
                if ((Guest || Rebuilding) && World.IsLoaded && !Authority.LocalAction(name))
                {
                    request.Cancel(Guest ? "Use the shared terminal." : "Restoring the mission.");
                    return;
                }
                if (name.StartsWith("map.", StringComparison.Ordinal) || name.StartsWith("travel.", StringComparison.Ordinal) ||
                    name.StartsWith("boarding.", StringComparison.Ordinal) || name.StartsWith("takeover.", StringComparison.Ordinal) ||
                    name.StartsWith("cargo.", StringComparison.Ordinal) || name.StartsWith("ship.", StringComparison.Ordinal) ||
                    name.StartsWith("trade.", StringComparison.Ordinal) ||
                    name.StartsWith("workshop.", StringComparison.Ordinal) ||
                    name.StartsWith("statistics.add.", StringComparison.Ordinal) ||
                    name == "difficulty.apply" || name == "campaign.threat" || name == "campaign.discover" ||
                    name == "derelict.configure" || name == "board.apply" || name == "board.select" ||
                    name == "log.enqueue" || name == "log.discover" ||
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
                else if (!game.AllReady || resuming != null || game.Stage != Stage.Mission)
                    command.Cancel("Waiting for players.");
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

        internal void Recover(MissionCheckpoint checkpoint)
        {
            using (var reader = new BinaryReader(new MemoryStream(game.RestoreCampaign, false))) ReadSnapshot(reader);
            using (var reader = new BinaryReader(new MemoryStream(game.RestoreFrame, false)))
            {
                restoring = WorldFrame.Read(reader);
                if (reader.BaseStream.Position != reader.BaseStream.Length || restoring.Stage != game.Stage ||
                    restoring.Dock != game.Ship || restoring.Galaxy != pendingFleet.Chart.Galaxy || restoring.Gate)
                    throw new InvalidDataException("Invalid recovery state. Resume the last hosted save.");
                if (checkpoint != null && restoring.Stage == Stage.Boarding &&
                    checkpoint.Frame.Dock == restoring.Dock && checkpoint.Frame.SystemId == restoring.SystemId &&
                    checkpoint.Frame.Galaxy == restoring.Galaxy) resuming = checkpoint;
                if (game.RestartMission && resuming == null && game.InterruptedMission >= 0)
                    game.FleetNotice = "No complete mission update. Restarting from boarding.";
            }
        }

        void ClearAttempt()
        {
            appliedMission = null;
            appliedEpoch = 0;
            accepted = null;
            memory = null;
            pausedHere = announcedPause = false;
            heldTime = null;
            MissionMessages.Clear();
            Presentation.ClearAlerts();
            HazardFrame.Clear();
            RoomEdges.Clear();
            FrameIndex<Room>.Refresh(null);
            FrameIndex<Corridor>.Refresh(null);
            FrameIndex<LootItem>.Refresh(null);
            controls.Clear();
            Departure.Clear();
            Motion.Clear();
            Enemies.Clear();
            Effects.Clear();
            Drops.Clear();
            RecoveredItems.Clear();
            Checks.ForgetMission();
        }

        public void Clear()
        {
            crew.Clear();
            highlights?.Clear();
            highlights = null;
            if (game != null) game.Notification -= Show;
            Active = null;
            NativePiloting.Game = game = null;
            NavigationGuard.Map = null;
            SystemPreview.Clear();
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
            ClearAttempt();
            Guest = following = false;
            latest = restoring = cachedMap = null;
            resuming = null;
            primed = false;
            nextCheckpoint = 0;
            pendingFleet = null;
            published = publishedMods = history = fleetState = null;
            campaignBuffer?.Close();
            campaignBuffer = null;
            hostEdits = null;
            beforeHostEdit = null;
            fleetUpdates.Clear();
            nextNotice = 0;
            appliedRevision = 0;
            navigation = null;
            resettingMap = null;
            requestedReset = RunReset.None;
            appliedReset = 0;
            nextHistory = nextFleet = fleetEpoch = 0;
            CampaignJournal.Clear();
            nextTransition = 0;
            MissionLog.Clear();
            Checks.Clear();
        }

        public void Write(BinaryWriter writer)
        {
            // The host publishes the start packet before the local scene joins.
            // A Fleet Full dialog still needs live acknowledgements. The
            // takeover leaves the hulls intact until BeginExit commits it.
            if (game == null || GlobalSettings.FirstTimeIn || requestedReset != RunReset.None)
                writer.Write((byte)Stage.Loading);
            else
            {
                if (!game.Restoring && OnlineRun.Active) game.Difficulty = CampaignDifficulty.Capture();
                WorldFrame.Write(writer, Drops, !game.AllReady, resuming != null);
                if (game.Stage == Stage.Exiting) game.MissionData = Departure.Locked;
                else if (game.Stage == Stage.Mission && resuming == null && GlobalSettings.MissionStarted &&
                    World.IsLoaded && DroneManager.Instance != null && GameplayManager.Instance != null)
                    game.MissionData = MissionMemory.Capture(game.MissionData, missionHistory);
            }
        }
        WorldFrame cachedMap;
        public void Read(BinaryReader reader)
        {
            latest = WorldFrame.Read(reader);
            cachedMap = latest.Stage == Stage.Map || latest.Stage == Stage.Boarding ? latest : null;
        }

        // Only the immutable decoded map is reusable. FollowMap must still run
        // for local travel, boarding, new snapshots and acknowledgements.
        internal bool ReuseMap()
        {
            if (cachedMap == null) return false;
            latest = cachedMap;
            return true;
        }
        public void ReadSnapshot(BinaryReader reader)
        {
            pendingFleet = CampaignSnapshot.Read(reader);
            if (game != null) game.ApplyingSnapshot = true;
        }
        public PilotInput ReadInput() => controls.Read();

        string[] hostEdits;
        byte[] beforeHostEdit;
        readonly System.Collections.Generic.Queue<WorldEvent> fleetUpdates = new System.Collections.Generic.Queue<WorldEvent>();
        int noticeReset;
        float nextNotice;

        void DropPreviousFleetNotices()
        {
            if (noticeReset == game.ResetEpoch) return;
            noticeReset = game.ResetEpoch;
            fleetUpdates.Clear();
            nextNotice = 0;
        }

        internal void TrackHostEdits(FleetEdit[] edits)
        {
            var state = FleetOperations.State(GlobalSettings.GameState.ThePlayer);
            FinishHostEdits(state);
            beforeHostEdit = state;
            hostEdits = FleetOperations.Describe(edits);
            nextFleet = 0;
        }

        void FinishHostEdits(byte[] state)
        {
            if (hostEdits == null) return;
            if (!Protocol.Matches(beforeHostEdit, state)) AnnounceEdits(game.HostSlot, hostEdits);
            hostEdits = null;
            beforeHostEdit = null;
        }

        void AnnounceEdits(int slot, string[] descriptions)
        {
            foreach (string change in descriptions)
                game.Broadcast(new WorldEvent(EventKind.FleetChange, slot: slot,
                    message: Protocol.Line(game.Players[slot] + " " + change)));
        }

        bool ExecuteFleet(int slot, FleetEdit[] edits)
        {
            if (resuming != null || World.IsLoaded || Travel.IsMoving || Maps.Universe == null || Maps.Universe.IsInTravelMode ||
                Boarding.Preparing != (game.Stage == Stage.Boarding) || fleetState == null) return false;
            var player = GlobalSettings.GameState.ThePlayer;
            // Native host actions can run between captures, even in this frame.
            var state = FleetOperations.State(player);
            FinishHostEdits(state);
            if (!Protocol.Matches(fleetState, state))
            {
                CaptureFleet(player, true);
                return false;
            }
            var descriptions = FleetOperations.Describe(edits);
            if (!FleetOperations.Apply(edits, fleetState)) return false;
            CaptureFleet(player, true, slot);
            AnnounceEdits(slot, descriptions);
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
            var state = FleetOperations.State(player, campaignBuffer, fleetState, out int fleetOffset);
            bool changed = state != fleetState;
            bool archiveChanged = false;
            // A trade moves equipment between the fleet and the chart.
            // Commit both sides of the exchange in the same checkpoint.
            if (force || history == null || game.Epoch != fleetEpoch || now >= nextHistory ||
                player.CurrentDockedDungeon is TradingPostInfo && (changed || CrewNavigation.Current == CrewView.Trading))
            {
                nextHistory = now + 1;
                var archive = CampaignSnapshot.Archive(galaxies, campaignBuffer, history);
                archiveChanged = history != archive;
                history = archive;
            }
            if (editor < 0) FinishHostEdits(state);
            if (changed)
            {
                fleetState = state;
                game.FleetChanged(editor < 0 ? game.HostSlot : editor);
                MapDisplay.Refresh();
            }
            // Mods can change independently of native inventory, even within one epoch.
            var mods = Multiplayer.CaptureState();
            if (published == null || changed || archiveChanged || !Protocol.Matches(publishedMods, mods))
            {
                published = CampaignSnapshot.Capture(state, fleetOffset, mods, history);
                publishedMods = mods;
            }
            else if (!force && now < nextCheckpoint && game.Epoch == fleetEpoch) return;
            byte[] checkpoint = null;
            if (!Travel.IsMoving && !Maps.Universe.IsInTravelMode &&
                (game.Stage == Stage.Boarding || game.Stage == Stage.Map))
            {
                var buffer = (MemoryStream)campaignBuffer.BaseStream;
                buffer.SetLength(0);
                WorldFrame.Write(campaignBuffer, Drops, true);
                if (buffer.Length > 1 && buffer.GetBuffer()[0] == (byte)game.Stage)
                    checkpoint = Session.Freeze(buffer, game.RestoreFrame);
            }
            game.PublishCampaign(published, checkpoint, !force && game.Epoch == fleetEpoch);
            nextCheckpoint = now + 3;
            fleetEpoch = game.Epoch;
        }

        void Show(WorldEvent value)
        {
            if (value.Kind == EventKind.FleetChange)
            {
                DropPreviousFleetNotices();
                fleetUpdates.Enqueue(value);
                return;
            }
            if (value.Native)
            {
                MissionMessages.Receive(game, value);
                return;
            }
            if (value.Kind == EventKind.Damage || value.Kind == EventKind.Projectile || value.Kind == EventKind.Effect)
            {
                if (!Guest) return;
                if (value.Kind == EventKind.Effect && value.Effect == MissionEffect.MapIdle)
                {
                    if (!World.IsLoaded && (game.Stage == Stage.Map || game.Stage == Stage.Boarding))
                        Presentation.Play(value, null);
                }
                else if (game.Stage == Stage.Mission) Effects.Enqueue(value);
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
            // The first native map update writes the intro to LAST_LOG_ID.
            // Take the first checkpoint after that initialization on both
            // peers so a slow reader cannot append to an imported counter.
            if (GlobalSettings.FirstTimeIn) return;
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
                    Presentation.MapIdle(GalaxyMapManager.Instance) = restoring.MapIdle;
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
            if (requestedReset != RunReset.None && mission != null) return;
            if (mission == null)
            {
                if (Maps.View == GalaxyMapState.None || Maps.Galaxy == null) return;
                if (WaitingForReset()) return;
                NavigationGuard.Map = GalaxyMapManager.Instance;
                game.Views[game.HostSlot] = CrewNavigation.MapView;
                game.Begin(Boarding.Preparing ? Stage.Boarding : Stage.Map,
                    WorldFrame.DockedAt(player), WorldFrame.Destination(player).InternalId, GalaxySaveFile.CurrentGalaxyID,
                    reset: requestedReset, seed: requestedReset == RunReset.None ? game.Seed : Campaign.UniverseSeed);
                if (requestedReset != RunReset.None)
                {
                    OnlineRun.ChangeSeed(game.Seed);
                    requestedReset = RunReset.None;
                }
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
                        ActionResult result;
                        following = resuming != null;
                        try { result = Boarding.Ready(true); }
                        finally { following = false; }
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
            // An API restart can replace the scene without visiting the map.
            // Invalidate old commands and readiness even on the same derelict.
            bool restarted = resuming == null && !mission.IsExiting && game.Stage == Stage.Mission &&
                appliedMission != null && appliedMission != mission.Id;
            if (restarted) ClearAttempt();
            if (resuming == null) appliedMission = mission.Id;
            game.Begin(mission.IsExiting ? Stage.Exiting : Stage.Mission, dock.InternalId, newAttempt: restarted);
            if (mission.IsExiting || ConsoleWindow3.Instance == null) return;
            if (resuming != null)
            {
                ResumeMission(mission);
                return;
            }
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
            RefreshAvailable();
            if (!mission.HasStarted && (MissionLog.Reading || GlobalSettings.ShowingGameOverlayWindow)) return;
            game.Ready();
            if (game.AllReady && !mission.HasStarted) MissionControl.Start(true);
        }

        void RefreshAvailable()
        {
            int mask = 0;
            foreach (var drone in DroneManager.Instance.dronesList)
                if (drone != null && !drone.IsDead && !drone.IsInSpace && drone.DroneNumber >= 1 &&
                    drone.DroneNumber <= PilotTable.Drones) mask |= 1 << drone.DroneNumber;
            // Revoke control on the transition. Clearing the seat every frame
            // also invalidates later loot or swap orders targeting the wreck.
            int disabled = game.Available & ~mask;
            for (int d = 1; d <= PilotTable.Drones; d++)
                if ((disabled & 1 << d) != 0) game.Pilots.Disable(d);
            game.Available = mask;
        }

        public void Update(ModContext mod)
        {
            if (World.IsLoaded && game.Stage == Stage.Mission)
            {
                game.Views[game.Slot] = CrewNavigation.MissionView;
                if (game.FirstOrder != null && GlobalSettings.MissionStarted && Terminal.Available &&
                    Terminal.InputText.Length == 0 && !MissionControl.IsPaused && !Dialogs.Visible &&
                    !GlobalSettings.ShowingGameOverlayWindow && AliasUI.Instance?.IsShowing != true)
                {
                    var order = game.TakeFirstOrder();
                    if (order != null) Terminal.Execute(order);
                }
            }
            MissionMessages.Flush(game);
            Checks.ReportOverflow(game, mod);
            if (!World.IsLoaded && (game.Stage == Stage.Map || game.Stage == Stage.Boarding))
            {
                CrewNavigation.BoardingPanels(game);
                game.Views[game.Slot] = CrewNavigation.MapView;
                if (Guest && Input.GetKeyDown(KeyCode.F) && CrewNavigation.OnMap(game) &&
                    !game.Reconnecting && game.Views[game.HostSlot] != CrewView.Travel)
                    game.FollowHost = !game.FollowHost;
                DropPreviousFleetNotices();
                if (game.FleetNotice != null)
                {
                    CrewHud.Notify(mod, game.FleetNotice, 4);
                    game.FleetNotice = null;
                    nextNotice = Time.realtimeSinceStartup + 4;
                }
                else if (fleetUpdates.Count != 0 && Time.realtimeSinceStartup >= nextNotice)
                {
                    var edit = fleetUpdates.Dequeue();
                    CrewHud.Notify(mod, edit.Message, 3, edit.Slot);
                    nextNotice = Time.realtimeSinceStartup + 3;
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
            else game.ApplyOrders(applyOrder);
            Departure.Tick(game);
            MissionLog.Tick(game);
            if (announcedPause != game.Synchronizing)
            {
                announcedPause = game.Synchronizing;
                if (ConsoleWindow3.Instance != null && game.Stage == Stage.Mission)
                    MissionMessages.Local(announcedPause ?
                        "Syncing with the host. Mission paused." : "Sync pause ended.", ConsoleMessageType.Healthy);
            }
            if ((game.Stage == Stage.Map || game.Stage == Stage.Boarding) && !World.IsLoaded && appliedMission != null)
            {
                navigation = new CrewNavigation();
                ClearAttempt();
                MissionLog.Clear();
            }
            int current = game.Reconnecting ? -2 : game.AllReady ? -1 : game.ReadyCount;
            if (lastReady == current) return;
            lastReady = current;
            string text = game.Reconnecting ? "Reconnecting to host..." : game.AllReady ? "All operators ready." :
                "Loading operators   " + current + "/" + game.Count;
            if (ConsoleWindow3.Instance != null) MissionMessages.Local(text, ConsoleMessageType.Healthy);
            else if (Maps.View != GalaxyMapState.None) CrewHud.Notify(mod, text, 2);
        }

        public void Follow(int slot)
        {
            var frame = latest;
            if (frame == null || frame.Stage == Stage.Loading || !GlobalSettings.GameStateIsLoaded) return;
            latest = null;
            var player = GlobalSettings.GameState?.ThePlayer;
            if (player?.CurrentDockedDungeon == null || player.CurrentStarSystem == null) return;
            CampaignDifficulty.Apply(game.Difficulty);
            if (World.IsLoaded)
            {
                var mission = Mission.Current;
                if (mission == null) return;
                // A reset can go straight to the map, even with a healthy
                // connection. A reconnect can miss the entire transition.
                bool differentAttempt = (frame.Stage == Stage.Mission || frame.Stage == Stage.Exiting) &&
                    (frame.Dock != player.CurrentDockedDungeon.InternalId ||
                        appliedMission == mission.Id && game.Epoch > appliedEpoch + (frame.Stage == Stage.Exiting ? 2 : 1));
                if (game.Stage == frame.Stage && (frame.Stage == Stage.Map || frame.Stage == Stage.Boarding || differentAttempt))
                {
                    if (Time.realtimeSinceStartup < nextTransition) return;
                    nextTransition = Time.realtimeSinceStartup + 1;
                    if (pendingFleet == null) game.RequestResync();
                    appliedRevision = 0;
                    controls.Clear();
                    Departure.CatchUp(mission.IsExiting);
                    return;
                }
                // A full mission refresh includes the boarding snapshot
                // for a possible host transfer. Session retains those bytes.
                // Once aboard, never queue that old fleet for the next map
                // or leave the guest waiting for a map edit to finish.
                if (pendingFleet != null && frame.Dock == player.CurrentDockedDungeon.InternalId &&
                    (frame.Stage == Stage.Mission || frame.Stage == Stage.Exiting))
                {
                    pendingFleet = null;
                    game.ApplyingSnapshot = false;
                }
                if (frame.Stage == Stage.Exiting && frame.Dock == player.CurrentDockedDungeon.InternalId)
                {
                    if (frame.Results != null && game.Stage == Stage.Exiting)
                        FollowDeparture(frame, mission, slot);
                    return;
                }
                if (mission.IsExiting || frame.Stage != Stage.Mission || frame.Dock != player.CurrentDockedDungeon.InternalId) return;
                if (game.Stage == Stage.Mission && mission.Id == appliedMission && game.Epoch != appliedEpoch)
                {
                    if (!MissionControl.Restart().Succeeded) throw new IOException("Could not follow mission restart.");
                    ClearAttempt();
                    MissionLog.Clear();
                    return;
                }
                ApplyMission(frame, mission, slot);
                return;
            }
            if (frame.Stage == Stage.Exiting)
            {
                // A fresh process reclaiming its EOS reservation has no local
                // exit yet. Load the locked boarding ship and replay the same
                // manifest before allowing it to acknowledge the debrief.
                if (Departure.Returning) { game.Ready(); return; }
                if (frame.Results == null || game.MissionData == null) return;
            }
            if (Maps.View == GalaxyMapState.None ||
                Travel.IsMoving || Time.realtimeSinceStartup < nextTransition) return;
            NavigationGuard.Map = GalaxyMapManager.Instance;
            FollowMap(frame, player);
        }

        void FollowMap(WorldFrame frame, LocalPlayer player)
        {
            if (GlobalSettings.FirstTimeIn) return;
            if (Maps.View != GalaxyMapState.Universe && Maps.View != GalaxyMapState.StarSystems &&
                Maps.View != GalaxyMapState.Dungeons) return;
            if (Maps.Galaxy == null || Maps.Universe.IsJumpingToGalaxy && !Maps.Universe.IsReadOnlyGalaxy) return;
            if (WaitingForReset() || Guest && FollowReset()) return;
            // A promoted guest must leave its private, unnumbered preview
            // before it can publish the map as the new host.
            if (game.Restoring && SystemPreview.Temporary != null)
            {
                Maps.SwitchTo(GalaxyMapState.StarSystems);
                return;
            }
            bool launch = frame.Stage == Stage.Mission || frame.Stage == Stage.Exiting;
            if (!launch) GlobalSettings.MissionTime = frame.Seconds;
            bool board = frame.Stage == Stage.Boarding || launch;
            bool moving = Maps.Galaxy.InternalID != frame.Galaxy || player.CurrentStarSystem.InternalId != frame.SystemId ||
                frame.Dock != 0 && player.CurrentDockedDungeon.InternalId != frame.Dock || frame.Gate ||
                game.Views[game.HostSlot] == CrewView.Travel;
            navigation.Override(board, moving);
            // A fresh guest can skip the normal departure from the nursery.
            // Restore this before travel, or the next system jump copies ordinary
            // ships into the nursery save and breaks the return gate.
            if (frame.NurseryComplete && !GameSaveFile.Get("NC", false))
                GameSaveFile.Save("NC", true);
            if (Maps.Galaxy.InternalID != frame.Galaxy)
            {
                nextTransition = Time.realtimeSinceStartup + 0.5f;
                StarChart.Jump(frame.Galaxy, frame.Preview);
                return;
            }
            bool refreshTrade = false;
            if (pendingFleet != null && pendingFleet.Chart.Galaxy == frame.Galaxy &&
                player.CurrentStarSystem.InternalId == frame.SystemId &&
                (frame.Dock == 0 || player.CurrentDockedDungeon.InternalId == frame.Dock))
            {
                if (!moving && !board && appliedRevision == game.FleetRevision)
                    Checks.CheckMap(game, player, true);
                var applyMods = Multiplayer.PrepareState(pendingFleet.ModState);
                pendingFleet.Chart.Apply();
                pendingFleet.Galaxies.Apply(galaxies);
                if (appliedRevision != game.FleetRevision || !Protocol.Matches(FleetFrame.Capture(player), appliedFleet))
                {
                    pendingFleet.Fleet.Apply(player);
                    frame.Resources.Apply(player);
                    appliedFleet = FleetFrame.Capture(player);
                    appliedRevision = game.FleetRevision;
                    if (CrewNavigation.Current != CrewView.Trading) CrewNavigation.Refresh(game, game.FleetEditor);
                    MapDisplay.Refresh();
                }
                pendingFleet.Journal.Apply();
                pendingFleet.Flights?.Apply();
                refreshTrade = CrewNavigation.Current == CrewView.Trading;
                applyMods();
                pendingFleet = null;
                game.ApplyingSnapshot = false;
                Checks.CaptureMap(player);
            }
            if (pendingFleet == null) frame.Equipment.Apply();
            if (Boarding.Preparing)
            {
                if (pendingFleet != null) return;
                if (launch)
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
                refreshTrade |= CrewNavigation.Current == CrewView.Trading &&
                    (player.Inventory.Scrap != frame.Resources.Scrap ||
                     player.Inventory.PropulsionFuelReserve != frame.Resources.Reserve ||
                     player.Inventory.JumpFuel != frame.Resources.Jump);
                frame.Resources.Apply(player);
                if (refreshTrade) FleetFocus.RefreshTrade();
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
            frame.Collector?.Apply();
            Motion.Apply(frame.Drones, instant);
            GameplayManager.Instance.missionProfitLoss = frame.Profit;
            frame.Salvage.Apply();
            Drops.Apply(frame.Drops);
        }

        void ApplyState(WorldFrame frame, MissionSnapshot mission, int slot)
        {
            var continuation = Rebuilding ? null : frame.PrepareContinuation(mission.Id);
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
                if (!frame.Started)
                    for (int i = 0; i < doors.Length; i++)
                        Presentation.DoorSound.Board(doors[i].Native, frame.Doors[i].BoardingSound);
                // The API records the original layout on its first checkpoint.
                // A perpendicular redock swaps the bay collider's width and
                // height. Record the generated layout before moving the bay,
                // as the host did, then validate and restore the continuation
                // once all actor references have been bound.
                DuskersAPI.MissionCheckpoint.Capture(CheckpointParts.Clock);
                appliedMission = mission.Id;
                appliedEpoch = game.Epoch;
                Motion.Clear();
                Enemies.Clear();
                Drops.Clear();
                controls.Clear();
                World.FindDrone(slot + 1)?.Select();
            }
            bool snap = !Guest || Checks.CheckMission(game, frame, this, rooms, doors);
            snap |= frame.BoardingShip?.Apply() == true;
            foreach (var device in frame.Devices) device.Apply(true, frame.Drones);
            for (int i = 0; i < rooms.Length; i++) frame.Rooms[i].Apply(rooms[i]);
            for (int i = 0; i < doors.Length; i++) frame.Doors[i].Apply(doors[i]);
            foreach (var device in frame.Devices) device.Apply(false, frame.Drones);
            frame.Resources.Apply(GlobalSettings.GameState.ThePlayer);
            ApplyCrew(frame, snap || !mission.HasStarted || frame.Paused);
            Enemies.Apply(frame.Enemies);
            var manager = EnemyManager.Instance;
            if (manager != null && manager.DidEverHurtEnemy != frame.HurtEnemy)
                Authority.Set(manager, "DidEverHurtEnemy", frame.HurtEnemy);
            continuation?.Invoke();
            if (Guest) Effects.Render(Enemies);
        }

        void ApplyMission(WorldFrame frame, MissionSnapshot mission, int slot)
        {
            if (ConsoleWindow3.Instance == null) return;
            if (frame.Restoring)
            {
                if (!MissionLog.Reading && (!GlobalSettings.ShowingGameOverlayWindow ||
                    MissionControl.CompleteBriefing().Succeeded)) game.Ready();
                return;
            }
            ApplyState(frame, mission, slot);
            if (!frame.Log.Follow()) return;
            game.Ready();
            if (!mission.HasStarted)
            {
                if (!frame.Started || !game.AllReady || !MissionControl.Start(true).Succeeded) return;
                FollowPilot();
            }
            if (frame.Paused && !MissionControl.IsPaused) pausedHere = MissionControl.Pause().Succeeded;
            if (!frame.Paused && pausedHere && MissionControl.Resume().Succeeded) pausedHere = false;
            if (frame.Speed > 0 && frame.Speed != MissionControl.Speed) MissionControl.SetSpeed(frame.Speed);
            heldTime = frame.ClockHeld ? frame.Seconds : (float?)null;
            if (frame.Paused || frame.ClockHeld || Mathf.Abs(MissionControl.Seconds - frame.Seconds) > 0.15f)
                MissionControl.SetTimer(frame.Seconds);
            if (frame.Started && game.Stage == Stage.Mission && game.MissionData != null && memory?.Data != game.MissionData)
            {
                memory = MissionMemory.Read(game.MissionData);
                memory.Apply();
            }
            frame.Equipment.Apply();
            frame.Hazards.Apply();
            frame.Systems.Apply();
            RememberMission(frame);
            game.AppliedWorld();
        }
    }
}
