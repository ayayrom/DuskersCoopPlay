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

        public void Join(ModContext mod)
        {
            Guest = true;
            terminal = Terminal.Executing.Subscribe(mod, command =>
            {
                if (World.IsLoaded) controls.Command(command);
            });
            boarding = Boarding.Checking.Subscribe(mod, request =>
            {
                if (!following) request.Cancel("The host starts boarding.");
            });
            travel = Travel.Departing.Subscribe(mod, request =>
            {
                if (!following) request.Cancel("The host chooses travel.");
            });
        }

        public void Clear()
        {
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
        public PilotInput ReadInput() => Guest ? controls.Read() : new PilotInput();
        public void Drive(PilotInput control) => GuestControls.Apply(control);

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
                    MissionControl.Extract();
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
            if (!mission.HasStarted)
            {
                if (frame.Started) MissionControl.Start(true);
                return;
            }
            var rooms = World.Rooms;
            var doors = World.Doors;
            if (mission.Id != appliedMission)
            {
                if (rooms.Length != frame.Rooms.Length || doors.Length != frame.Doors.Length)
                    throw new IOException("Ship layouts differ. Check game and mod versions.");
                for (int i = 0; i < rooms.Length; i++)
                    if (!SamePoint(rooms[i].Center, frame.Rooms[i].Center))
                        throw new IOException("Room coordinates differ from host.");
                appliedMission = mission.Id;
                controls.Clear();
                World.FindDrone(slot + 1)?.Select();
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
