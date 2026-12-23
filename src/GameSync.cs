using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class GameSync
    {
        WorldFrame latest;
        string appliedMission;
        float nextTransition;
        bool pausedHere;
        public bool Guest { get; private set; }
        bool following;
        IDisposable terminal, boarding, travel;
        readonly GuestControls controls = new GuestControls();

        Session game;
        IDisposable exit, loading;
        int lastReady = -1;
        public void Join(ModContext mod, Session session)
        {
            NativePiloting.Game = game = session;
            Guest = !game.Hosting;
            game.Notification += Show;
            loading = Screens.Loading.Subscribe(mod, progress =>
            {
                if (progress.Status != null && !progress.Status.StartsWith("Co-op "))
                    progress.Status = "Co-op " + game.ReadyCount + "/" + game.Count + "   " + progress.Status;
            });
            terminal = Terminal.Executing.Subscribe(mod, command =>
            {
                if (!World.IsLoaded) return;
                if (!game.AllReady) command.Cancel("Waiting for players.");
                else if (Guest || command.Name == "navigate" || command.Name == "nav" || command.Name == "stop")
                    controls.Command(command);
            });
            exit = MissionControl.ExitRequested.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host starts extraction.");
            });
            boarding = Boarding.Checking.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host starts boarding.");
            });
            travel = Travel.Departing.Subscribe(mod, request =>
            {
                if (!following && (Guest || !game.AllReady)) request.Cancel("The host chooses travel.");
            });
        }

        public void Clear()
        {
            if (game != null) game.Notification -= Show;
            NativePiloting.Game = game = null;
            loading?.Dispose();
            exit?.Dispose();
            loading = exit = null;
            lastReady = -1;
            terminal?.Dispose();
            boarding?.Dispose();
            travel?.Dispose();
            terminal = boarding = travel = null;
            if (pausedHere && World.IsLoaded) MissionControl.Resume();
            pausedHere = Guest = following = false;
            appliedMission = null;
            latest = null;
            nextTransition = 0;
            controls.Clear();
        }

        public void Write(BinaryWriter writer) => WorldFrame.Write(writer);
        public void Read(BinaryReader reader) => latest = WorldFrame.Read(reader);
        public PilotInput ReadInput() => controls.Read();

        void Show(WorldEvent value)
        {
            if (ConsoleWindow3.Instance == null) return;
            foreach (string line in value.Describe(game.Players).Split('\n'))
                ConsoleWindow3.SendConsoleResponse(line, ConsoleMessageType.Healthy);
        }

        public void PrepareHost()
        {
            var player = GlobalSettings.GameState?.ThePlayer;
            var dock = player?.CurrentDockedDungeon;
            if (dock == null || player.CurrentStarSystem == null) return;
            var mission = Mission.Current;
            if (mission == null)
            {
                if (Maps.View == GalaxyMapState.None || Travel.IsMoving) return;
                game.Begin(Boarding.Preparing ? Stage.Boarding : Stage.Map, dock.InternalId);
                game.Ready();
                return;
            }
            game.Begin(mission.IsExiting ? Stage.Exiting : Stage.Mission, dock.InternalId);
            if (mission.IsExiting || ConsoleWindow3.Instance == null) return;
            int mask = 0;
            foreach (var drone in DroneManager.Instance.dronesList)
                if (drone != null && !drone.IsDead && !drone.IsInSpace && drone.DroneNumber >= 1 &&
                    drone.DroneNumber <= PilotTable.Drones) mask |= 1 << drone.DroneNumber;
            for (int d = 1; d <= PilotTable.Drones; d++)
                if ((mask & 1 << d) == 0) game.Pilots.Disable(d);
            game.Available = mask;
            game.Ready();
            if (game.AllReady && !mission.HasStarted) MissionControl.Start(true);
        }

        public void Update(ModContext mod)
        {
            if (Guest) Follow(game.Slot);
            else game.ApplyOrders((slot, input) => GuestControls.Apply(input));
            int current = game.Reconnecting ? -2 : game.AllReady ? -1 : game.ReadyCount;
            if (lastReady == current) return;
            lastReady = current;
            string text = game.Reconnecting ? "Reconnecting to host..." : game.AllReady ? "All operators ready." :
                "Loading operators   " + current + "/" + game.Count;
            if (ConsoleWindow3.Instance != null) ConsoleWindow3.SendConsoleResponse(text, ConsoleMessageType.Healthy);
            else if (Maps.View != GalaxyMapState.None) Screens.Notify(mod, text, 2);
        }

        public void Follow(int slot)
        {
            var frame = latest;
            if (frame == null || frame.Stage == Stage.Loading) return;
            latest = null;
            var player = GlobalSettings.GameState?.ThePlayer;
            if (player?.CurrentDockedDungeon == null || player.CurrentStarSystem == null) return;
            if (World.IsLoaded)
            {
                var mission = Mission.Current;
                if (mission == null || mission.IsExiting) return;
                if (frame.Stage == Stage.Mission && frame.Dock == player.CurrentDockedDungeon.InternalId)
                    ApplyMission(frame, mission, slot);
                else if (mission.HasStarted && Time.realtimeSinceStartup >= nextTransition)
                {
                    nextTransition = Time.realtimeSinceStartup + 1;
                    following = true;
                    try { MissionControl.Extract(); }
                    finally { following = false; }
                }
                return;
            }
            if (frame.Stage == Stage.Exiting || Maps.View == GalaxyMapState.None ||
                Travel.IsMoving || Time.realtimeSinceStartup < nextTransition) return;
            following = true;
            try { FollowMap(frame, player); }
            finally { following = false; }
        }

        void FollowMap(WorldFrame frame, LocalPlayer player)
        {
            if (Maps.View != GalaxyMapState.Universe && Maps.View != GalaxyMapState.StarSystems &&
                Maps.View != GalaxyMapState.Dungeons) return;
            bool board = frame.Stage == Stage.Boarding || frame.Stage == Stage.Mission;
            if (Boarding.Preparing)
            {
                if (frame.Stage == Stage.Mission)
                {
                    if (player.CurrentDockedDungeon.InternalId != frame.Dock)
                        throw new IOException("Boarding target mismatch.");
                    if (Boarding.Ready().Succeeded) nextTransition = Time.realtimeSinceStartup + 1;
                }
                else if (frame.Stage == Stage.Boarding) game.Ready();
                else if (!board)
                    AccessTools.Method(typeof(GalaxyMapManager), "CancelButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                return;
            }
            if (player.CurrentStarSystem.InternalId != frame.SystemId)
            {
                var system = Array.Find(Maps.Systems, s => s.InternalId == frame.SystemId);
                if (system == null) throw new IOException("Different star systems. Check game and mod versions.");
                if (Maps.View != GalaxyMapState.StarSystems) Maps.SwitchTo(GalaxyMapState.StarSystems);
                else Travel.Jump(system);
                return;
            }
            if (Maps.SelectedShip == null && Maps.View == GalaxyMapState.Dungeons) return;
            var ships = Maps.Locations;
            // The new system can exist for several frames before its ships are populated.
            if (frame.Ships != null && frame.Ships.Length > 0 && ships.Length > 0)
            {
                if (ships.Length != frame.Ships.Length ||
                    Array.Exists(ships, s => Array.IndexOf(frame.Ships, s.InternalId) < 0))
                    throw new IOException("Ship lists differ. Check game and mod versions.");
                foreach (var drone in Fleet.Members)
                {
                    int n = drone.DroneNumber;
                    if (n > 0 && n < frame.Names.Length && !string.IsNullOrEmpty(frame.Names[n]) &&
                        drone.DroneName != frame.Names[n]) drone.DroneName = frame.Names[n];
                }
            }

            bool travel = player.CurrentDockedDungeon.InternalId != frame.Dock;
            if (!travel && frame.Stage == Stage.Map && ships.Length > 0) game.Ready();
            var view = board || travel ? GalaxyMapState.Dungeons : frame.View;
            if (view != Maps.View)
            {
                if (view == GalaxyMapState.Dungeons && Maps.View == GalaxyMapState.StarSystems)
                {
                    var preview = Array.Find(Maps.Systems, s => s.InternalId == frame.SelectedSystem);
                    Maps.Preview(travel || board || preview == null ? Maps.CurrentSystem : preview);
                }
                else Maps.SwitchTo(view);
                return;
            }
            if (view == GalaxyMapState.StarSystems)
            {
                var selected = Array.Find(Maps.Systems, s => s.InternalId == frame.SelectedSystem);
                if (selected != null && selected != Maps.SelectedSystem) Maps.Select(selected);
                return;
            }
            if (view != GalaxyMapState.Dungeons) return;
            if (travel)
            {
                var ship = Array.Find(ships, s => s.InternalId == frame.Dock);
                if (ship != null) Travel.Visit(ship);
                return;
            }
            int target = board ? frame.Dock : frame.Selected;
            var list = Maps.SelectedShip?.Parent?.Dungeons;
            var selection = list?.Find(ship => ship.InternalId == target);
            if (selection == null) return;
            if (selection != Maps.SelectedShip) Maps.Select(selection);
            else if (board && Boarding.Open().Succeeded) nextTransition = Time.realtimeSinceStartup + 0.4f;
        }

        static bool SamePoint(Vector3 a, Vector3 b) => Mathf.Abs(a.x - b.x) < 0.1f && Mathf.Abs(a.y - b.y) < 0.1f;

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
                    if (!SamePoint(rooms[i].Center, frame.Rooms[i].Center))
                        throw new IOException("Room coordinates differ from host.");
                for (int i = 0; i < doors.Length; i++)
                    if (!SamePoint(doors[i].Position, frame.Doors[i].Position))
                        throw new IOException("Door coordinates differ from host.");
                appliedMission = mission.Id;
                controls.Clear();
                World.FindDrone(slot + 1)?.Select();
            }
            game.Ready();
            if (!mission.HasStarted)
            {
                if (frame.Started && game.AllReady) MissionControl.Start(true);
                return;
            }
            if (frame.Paused && !MissionControl.IsPaused) pausedHere = MissionControl.Pause().Succeeded;
            if (!frame.Paused && pausedHere && MissionControl.Resume().Succeeded) pausedHere = false;
            if (Mathf.Abs(MissionControl.Seconds - frame.Seconds) > 0.3f) MissionControl.SetTimer(frame.Seconds);
            for (int i = 0; i < rooms.Length; i++)
            {
                var room = rooms[i];
                var remote = frame.Rooms[i];
                if (remote.Known && !room.IsDiscovered) room.Discover();
                if (remote.Explored && !room.IsExplored) room.SetExplored(true);
                if (remote.Powered != room.IsPowered) room.SetPower(remote.Powered);
            }
            for (int i = 0; i < doors.Length; i++)
            {
                var door = doors[i];
                var remote = frame.Doors[i];
                if (!SamePoint(door.Position, remote.Position)) continue;
                if (remote.Powered != door.IsPowered) door.SetPower(remote.Powered);
                if (remote.Open && door.State == DoorState.Closed) door.Open();
                if (!remote.Open && door.State == DoorState.Open) door.Close();
            }
            foreach (var state in frame.Drones)
            {
                var drone = World.FindDrone(state.Number);
                if (drone == null) continue;
                if (drone.Name != state.Name) drone.Rename(state.Name);
                var native = drone.Native;
                var position = state.Position;
                position.z = drone.Position.z;
                native.transform.position = position;
                native.transform.rotation = Quaternion.Euler(0, 0, state.Angle);
                if (state.Maximum > 0 && drone.MaxHealth != state.Maximum) native.OverrideTotalHitpoints(state.Maximum);
                if (state.Health <= 0 && !native.IsDead) drone.Disable();
                else if (state.Health > 0 && native.IsDead) drone.Revive(state.Health);
                else if (state.Health > 0 && drone.Health != state.Health) native.OverrideCurrentHitpoints(state.Health);
            }
            var enemies = Enemies.All;
            for (int i = 0; i < enemies.Length && i < frame.Enemies.Length; i++)
            {
                var enemy = enemies[i];
                var remote = frame.Enemies[i];
                if (enemy.Kind != remote.Kind || enemy.IsDead || remote.Dead) continue;
                var point = remote.Position;
                point.z = enemy.Position.z;
                enemy.Native.SetPosition(point);
            }
        }
    }
}
